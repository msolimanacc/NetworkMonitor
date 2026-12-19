use std::time::Duration;

use futures_util::StreamExt;
use tokio::sync::{mpsc, watch};
use tokio_tungstenite::connect_async;
use tokio_tungstenite::tungstenite::client::IntoClientRequest;
use tokio_tungstenite::tungstenite::http::HeaderValue;
use tokio_tungstenite::tungstenite::Message;
use tracing::{debug, info, warn};
use url::Url;

use crate::models::WsEnvelope;

#[derive(Debug, Clone, PartialEq, Eq)]
pub enum WsAuth {
    Bearer(String),
    DeviceToken(String),
}

#[derive(Debug, Clone)]
pub struct WsClientConfig {
    pub base_url: String,
    pub auth: WsAuth,
    pub initial_backoff: Duration,
    pub max_backoff: Duration,
}

impl WsClientConfig {
    pub fn new(base_url: impl Into<String>, auth: WsAuth) -> Self {
        Self {
            base_url: base_url.into(),
            auth,
            initial_backoff: Duration::from_secs(1),
            max_backoff: Duration::from_secs(30),
        }
    }

    pub fn build_ws_url(&self) -> Result<Url, String> {
        let base = self.base_url.trim().trim_end_matches('/');
        let ws_base = if let Some(rest) = base.strip_prefix("https://") {
            format!("wss://{rest}")
        } else if let Some(rest) = base.strip_prefix("http://") {
            format!("ws://{rest}")
        } else if base.starts_with("ws://") || base.starts_with("wss://") {
            base.to_string()
        } else {
            return Err(format!("Unsupported server URL scheme: {base}"));
        };

        let url_str = format!("{ws_base}/ws/events");
        Url::parse(&url_str).map_err(|e| format!("Invalid WebSocket URL '{url_str}': {e}"))
    }
}

pub struct WsClient {
    config: WsClientConfig,
}

impl WsClient {
    pub fn new(config: WsClientConfig) -> Self {
        Self { config }
    }

    /// Computes exponential backoff duration capped at `max_backoff`.
    pub fn next_backoff(current: Duration, max_backoff: Duration) -> Duration {
        let doubled = current.saturating_mul(2);
        if doubled > max_backoff {
            max_backoff
        } else {
            doubled
        }
    }

    /// Connects to `/ws/events` with automatic exponential backoff reconnect.
    /// Emits parsed `WsEnvelope` messages on `events_tx` until `shutdown_rx` becomes `true`
    /// or `events_tx` is dropped.
    pub async fn run(
        self,
        events_tx: mpsc::Sender<WsEnvelope>,
        mut shutdown_rx: watch::Receiver<bool>,
    ) {
        let mut backoff = self.config.initial_backoff;

        loop {
            if *shutdown_rx.borrow() {
                info!("WebSocket client shutting down");
                break;
            }

            let url = match self.config.build_ws_url() {
                Ok(u) => u,
                Err(e) => {
                    warn!("WebSocket URL error: {e}");
                    return;
                }
            };

            let mut request = match url.as_str().into_client_request() {
                Ok(r) => r,
                Err(e) => {
                    warn!("Failed to construct WebSocket request: {e}");
                    return;
                }
            };

            match &self.config.auth {
                WsAuth::Bearer(jwt) => {
                    if let Ok(val) = HeaderValue::from_str(&format!("Bearer {jwt}")) {
                        request.headers_mut().insert("Authorization", val);
                    }
                }
                WsAuth::DeviceToken(tok) => {
                    if let Ok(val) = HeaderValue::from_str(tok) {
                        request.headers_mut().insert("X-Device-Token", val);
                    }
                }
            }

            info!(%url, "Connecting to WebSocket event stream");
            match connect_async(request).await {
                Ok((stream, _resp)) => {
                    info!(%url, "WebSocket connected");
                    backoff = self.config.initial_backoff;
                    let (_, mut read) = stream.split();

                    loop {
                        tokio::select! {
                            changed = shutdown_rx.changed() => {
                                if changed.is_err() || *shutdown_rx.borrow() {
                                    info!("WebSocket client received shutdown signal");
                                    return;
                                }
                            }
                            msg = read.next() => {
                                match msg {
                                    Some(Ok(Message::Text(text))) => {
                                        match serde_json::from_str::<WsEnvelope>(&text) {
                                            Ok(env) => {
                                                let is_revoke = env.event_type == "command.revoke";
                                                if events_tx.send(env).await.is_err() {
                                                    debug!("WebSocket consumer dropped; stopping");
                                                    return;
                                                }
                                                if is_revoke {
                                                    info!("Received command.revoke; closing WebSocket loop");
                                                    return;
                                                }
                                            }
                                            Err(e) => {
                                                warn!(error = %e, "Failed to parse WebSocket envelope");
                                            }
                                        }
                                    }
                                    Some(Ok(Message::Close(_))) => {
                                        info!("WebSocket closed by server");
                                        break;
                                    }
                                    Some(Ok(_)) => {}
                                    Some(Err(e)) => {
                                        warn!(error = %e, "WebSocket read error");
                                        break;
                                    }
                                    None => {
                                        info!("WebSocket stream ended");
                                        break;
                                    }
                                }
                            }
                        }
                    }
                }
                Err(e) => {
                    warn!(error = %e, "WebSocket connection failed");
                }
            }

            let wait = backoff;
            backoff = Self::next_backoff(backoff, self.config.max_backoff);
            debug!(delay_ms = wait.as_millis() as u64, "Reconnecting WebSocket after backoff");

            tokio::select! {
                _ = tokio::time::sleep(wait) => {}
                changed = shutdown_rx.changed() => {
                    if changed.is_err() || *shutdown_rx.borrow() {
                        return;
                    }
                }
            }
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn builds_ws_and_wss_urls() {
        let http_cfg = WsClientConfig::new("http://192.0.2.10:8080/", WsAuth::DeviceToken("t".into()));
        assert_eq!(
            http_cfg.build_ws_url().unwrap().as_str(),
            "ws://192.0.2.10:8080/ws/events"
        );

        let https_cfg = WsClientConfig::new("https://netmon.example.com", WsAuth::Bearer("j".into()));
        assert_eq!(
            https_cfg.build_ws_url().unwrap().as_str(),
            "wss://netmon.example.com/ws/events"
        );
    }

    #[test]
    fn exponential_backoff_caps_at_max() {
        let max = Duration::from_secs(30);
        assert_eq!(WsClient::next_backoff(Duration::from_secs(1), max), Duration::from_secs(2));
        assert_eq!(WsClient::next_backoff(Duration::from_secs(16), max), Duration::from_secs(30));
        assert_eq!(WsClient::next_backoff(Duration::from_secs(30), max), Duration::from_secs(30));
    }
}
