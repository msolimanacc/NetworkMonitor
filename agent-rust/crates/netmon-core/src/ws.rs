use std::fmt;
use std::time::{Duration, SystemTime, UNIX_EPOCH};

use futures_util::{SinkExt, StreamExt};
use tokio::sync::{mpsc, watch};
use tokio_tungstenite::connect_async_with_config;
use tokio_tungstenite::tungstenite::client::IntoClientRequest;
use tokio_tungstenite::tungstenite::http::HeaderValue;
use tokio_tungstenite::tungstenite::protocol::WebSocketConfig;
use tokio_tungstenite::tungstenite::Message;
use tracing::{debug, info, warn};
use url::Url;

use crate::api::is_loopback_host;
use crate::models::WsEnvelope;

const PING_INTERVAL: Duration = Duration::from_secs(30);
const IDLE_READ_TIMEOUT: Duration = Duration::from_secs(90);
const MAX_WS_MESSAGE_BYTES: usize = 1024 * 1024; // 1 MiB

#[derive(Clone, PartialEq, Eq)]
pub enum WsAuth {
    Bearer(String),
    DeviceToken(String),
}

impl fmt::Debug for WsAuth {
    fn fmt(&self, f: &mut fmt::Formatter<'_>) -> fmt::Result {
        match self {
            Self::Bearer(_) => write!(f, "WsAuth::Bearer([REDACTED])"),
            Self::DeviceToken(_) => write!(f, "WsAuth::DeviceToken([REDACTED])"),
        }
    }
}

#[derive(Debug, Clone)]
pub struct WsClientConfig {
    pub base_url: String,
    pub auth: WsAuth,
    pub allow_insecure_http: bool,
    pub device_id: Option<uuid::Uuid>,
    pub initial_backoff: Duration,
    pub max_backoff: Duration,
}

impl WsClientConfig {
    pub fn new(base_url: impl Into<String>, auth: WsAuth) -> Self {
        Self {
            base_url: base_url.into(),
            auth,
            allow_insecure_http: false,
            device_id: None,
            initial_backoff: Duration::from_secs(1),
            max_backoff: Duration::from_secs(30),
        }
    }

    pub fn with_allow_insecure_http(mut self, allow: bool) -> Self {
        self.allow_insecure_http = allow;
        self
    }

    pub fn with_device_id(mut self, device_id: uuid::Uuid) -> Self {
        self.device_id = Some(device_id);
        self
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

        let raw = Url::parse(&ws_base)
            .map_err(|e| format!("Invalid WebSocket base URL '{ws_base}': {e}"))?;
        if !raw.username().is_empty() || raw.password().is_some() {
            return Err("WebSocket server URL must not contain embedded credentials.".to_string());
        }
        if raw.query().is_some() || raw.fragment().is_some() {
            return Err("WebSocket server URL must not contain query parameters or fragments.".to_string());
        }

        let url_str = format!("{ws_base}/ws/events");
        let parsed = Url::parse(&url_str)
            .map_err(|e| format!("Invalid WebSocket URL '{url_str}': {e}"))?;

        if parsed.scheme() == "ws" && !is_loopback_host(&parsed) && !self.allow_insecure_http {
            return Err("Plaintext ws:// to non-loopback hosts is refused by default; use wss:// or explicitly enable allow_insecure_http.".to_string());
        }

        Ok(parsed)
    }

    pub fn apply_auth_header(
        &self,
        headers: &mut tokio_tungstenite::tungstenite::http::HeaderMap,
    ) -> Result<(), String> {
        match &self.auth {
            WsAuth::Bearer(jwt) => {
                let val = HeaderValue::from_str(&format!("Bearer {jwt}"))
                    .map_err(|e| format!("Invalid bearer token header value: {e}"))?;
                headers.insert("Authorization", val);
            }
            WsAuth::DeviceToken(tok) => {
                let val = HeaderValue::from_str(tok)
                    .map_err(|e| format!("Invalid device token header value: {e}"))?;
                headers.insert("X-Device-Token", val);
            }
        }
        Ok(())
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

    fn jittered_backoff(base: Duration) -> Duration {
        let nanos = SystemTime::now()
            .duration_since(UNIX_EPOCH)
            .map(|d| d.subsec_nanos())
            .unwrap_or(0);
        // ±20% jitter
        let factor = 0.8 + ((nanos % 401) as f64 / 1000.0);
        Duration::from_secs_f64((base.as_secs_f64() * factor).max(0.1))
    }

    /// Connects to `/ws/events` with automatic exponential backoff reconnect.
    /// Emits parsed `WsEnvelope` messages on `events_tx` until `shutdown_rx` becomes `true`
    /// or `events_tx` is dropped.
    pub async fn run(
        self,
        events_tx: mpsc::Sender<WsEnvelope>,
        shutdown_rx: watch::Receiver<bool>,
    ) {
        self.run_with_status(events_tx, shutdown_rx, None).await;
    }

    pub async fn run_with_status(
        self,
        events_tx: mpsc::Sender<WsEnvelope>,
        mut shutdown_rx: watch::Receiver<bool>,
        connected_tx: Option<watch::Sender<bool>>,
    ) {
        let mut backoff = self.config.initial_backoff;
        let is_cli_token = matches!(self.config.auth, WsAuth::DeviceToken(_));

        loop {
            if *shutdown_rx.borrow() {
                info!("WebSocket client shutting down");
                break;
            }

            let url = match self.config.build_ws_url() {
                Ok(u) => u,
                Err(e) => {
                    warn!("WebSocket URL error: {e}");
                    if let Some(tx) = &connected_tx {
                        let _ = tx.send(false);
                    }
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

            if let Err(e) = self.config.apply_auth_header(request.headers_mut()) {
                warn!("{e}");
                return;
            }

            let mut ws_cfg = WebSocketConfig::default();
            ws_cfg.max_message_size = Some(MAX_WS_MESSAGE_BYTES);
            ws_cfg.max_frame_size = Some(MAX_WS_MESSAGE_BYTES);

            info!(%url, "Connecting to WebSocket event stream");
            match connect_async_with_config(request, Some(ws_cfg), false).await {
                Ok((stream, _resp)) => {
                    info!(%url, "WebSocket connected");
                    if let Some(tx) = &connected_tx {
                        let _ = tx.send(true);
                    }
                    backoff = self.config.initial_backoff;
                    let (mut write, mut read) = stream.split();
                    let mut ping_interval = tokio::time::interval(PING_INTERVAL);
                    ping_interval.tick().await; // consume immediate tick
                    let mut last_activity = tokio::time::Instant::now();

                    loop {
                        tokio::select! {
                            changed = shutdown_rx.changed() => {
                                if changed.is_err() || *shutdown_rx.borrow() {
                                    info!("WebSocket client received shutdown signal");
                                    if let Some(tx) = &connected_tx {
                                        let _ = tx.send(false);
                                    }
                                    return;
                                }
                            }
                            _ = ping_interval.tick() => {
                                if last_activity.elapsed() > IDLE_READ_TIMEOUT {
                                    warn!("WebSocket idle timeout exceeded; reconnecting");
                                    break;
                                }
                                if let Err(e) = write.send(Message::Ping(Vec::new().into())).await {
                                    warn!(error = %e, "WebSocket ping failed; reconnecting");
                                    break;
                                }
                            }
                            msg = read.next() => {
                                last_activity = tokio::time::Instant::now();
                                match msg {
                                    Some(Ok(Message::Text(text))) => {
                                        match serde_json::from_str::<WsEnvelope>(&text) {
                                            Ok(env) => {
                                                let matches_self = match (self.config.device_id, env.device_id) {
                                                    (Some(self_id), Some(target_id)) => self_id == target_id,
                                                    _ => true,
                                                };
                                                let is_revoke = is_cli_token
                                                    && env.event_type == "command.revoke"
                                                    && matches_self;
                                                if events_tx.send(env).await.is_err() {
                                                    debug!("WebSocket consumer dropped; stopping");
                                                    if let Some(tx) = &connected_tx {
                                                        let _ = tx.send(false);
                                                    }
                                                    return;
                                                }
                                                if is_revoke {
                                                    info!("Received command.revoke; closing WebSocket loop");
                                                    if let Some(tx) = &connected_tx {
                                                        let _ = tx.send(false);
                                                    }
                                                    return;
                                                }
                                            }
                                            Err(e) => {
                                                warn!(error = %e, "Failed to parse WebSocket envelope");
                                            }
                                        }
                                    }
                                    Some(Ok(Message::Ping(payload))) => {
                                        let _ = write.send(Message::Pong(payload)).await;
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

                    if let Some(tx) = &connected_tx {
                        let _ = tx.send(false);
                    }
                }
                Err(e) => {
                    warn!(error = %e, "WebSocket connection failed");
                    if let Some(tx) = &connected_tx {
                        let _ = tx.send(false);
                    }
                }
            }

            let wait = Self::jittered_backoff(backoff);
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
    fn builds_ws_and_wss_urls_and_enforces_tls_by_default() {
        let loopback = WsClientConfig::new("http://127.0.0.1:8080/", WsAuth::DeviceToken("t".into()));
        assert_eq!(
            loopback.build_ws_url().unwrap().as_str(),
            "ws://127.0.0.1:8080/ws/events"
        );

        let insecure_remote =
            WsClientConfig::new("http://192.0.2.10:8080/", WsAuth::DeviceToken("t".into()));
        assert!(insecure_remote.build_ws_url().is_err());

        let allowed_remote = insecure_remote.with_allow_insecure_http(true);
        assert_eq!(
            allowed_remote.build_ws_url().unwrap().as_str(),
            "ws://192.0.2.10:8080/ws/events"
        );

        let https_cfg =
            WsClientConfig::new("https://netmon.example.com", WsAuth::Bearer("secret-jwt".into()));
        assert_eq!(
            https_cfg.build_ws_url().unwrap().as_str(),
            "wss://netmon.example.com/ws/events"
        );
        assert!(format!("{:?}", https_cfg.auth).contains("[REDACTED]"));
        assert!(!format!("{:?}", https_cfg.auth).contains("secret-jwt"));

        assert!(WsClientConfig::new("https://u:p@netmon.example.com", WsAuth::DeviceToken("t".into()))
            .build_ws_url()
            .is_err());
        assert!(WsClientConfig::new("https://netmon.example.com?x=1", WsAuth::DeviceToken("t".into()))
            .build_ws_url()
            .is_err());
        assert!(WsClientConfig::new("https://netmon.example.com#frag", WsAuth::DeviceToken("t".into()))
            .build_ws_url()
            .is_err());
    }

    #[test]
    fn rejects_invalid_auth_header_values() {
        let cfg = WsClientConfig::new("https://netmon.example.com", WsAuth::Bearer("bad\r\nheader".into()));
        let mut headers = tokio_tungstenite::tungstenite::http::HeaderMap::new();
        assert!(cfg.apply_auth_header(&mut headers).is_err());
    }

    #[test]
    fn exponential_backoff_caps_at_max() {
        let max = Duration::from_secs(30);
        assert_eq!(
            WsClient::next_backoff(Duration::from_secs(1), max),
            Duration::from_secs(2)
        );
        assert_eq!(
            WsClient::next_backoff(Duration::from_secs(16), max),
            Duration::from_secs(30)
        );
        assert_eq!(
            WsClient::next_backoff(Duration::from_secs(30), max),
            Duration::from_secs(30)
        );
    }
}
