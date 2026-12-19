use std::net::IpAddr;
use std::path::PathBuf;
use std::str::FromStr;
use std::sync::Arc;
use std::time::Duration;

use anyhow::{Context, Result};
use chrono::Utc;
use netmon_core::{
    ApiClient, CliCredentials, CliHeartbeatRequest, DaemonStatus, IpcCommand, IpcResponse,
    ModeChangedPayload, SetEnforcementPayload, WsAuth, WsClient, WsClientConfig, WsEnvelope,
};
use tokio::io::{AsyncBufReadExt, AsyncWriteExt, BufReader};
use tokio::sync::{mpsc, watch, RwLock};
use tracing::{error, info, warn};

use crate::firewall::{FirewallConfig, FirewallDriver};

pub const HEARTBEAT_INTERVAL: Duration = Duration::from_secs(30);
pub const AGENT_VERSION: &str = env!("CARGO_PKG_VERSION");

pub struct DaemonService {
    api: ApiClient,
    firewall: Arc<dyn FirewallDriver>,
    config_dir: PathBuf,
    creds: CliCredentials,
    status: Arc<RwLock<DaemonStatus>>,
    dns_override_ip: Option<IpAddr>,
    protected_ips: Vec<IpAddr>,
    shutdown_tx: watch::Sender<bool>,
    shutdown_rx: watch::Receiver<bool>,
}

impl DaemonService {
    pub fn new(
        api: ApiClient,
        firewall: Arc<dyn FirewallDriver>,
        config_dir: PathBuf,
        creds: CliCredentials,
        dns_override_ip: Option<IpAddr>,
        protected_ips: Vec<IpAddr>,
    ) -> Self {
        let (shutdown_tx, shutdown_rx) = watch::channel(false);
        let initial_status = DaemonStatus {
            running: true,
            firewall_active: false,
            dns_locked: false,
            enforcement_enabled: creds.firewall_enabled,
            master_mode: "Unknown".to_string(),
            override_mode: creds.override_mode.clone(),
            dns_server: Some(creds.dns_server.clone()),
            dns_port: creds.dns_port,
            device_id: Some(creds.device_id),
            last_heartbeat_utc: None,
            last_policy_sync_utc: None,
            last_error: None,
        };
        Self {
            api,
            firewall,
            config_dir,
            creds,
            status: Arc::new(RwLock::new(initial_status)),
            dns_override_ip,
            protected_ips,
            shutdown_tx,
            shutdown_rx,
        }
    }

    pub async fn status(&self) -> DaemonStatus {
        self.status.read().await.clone()
    }

    pub fn request_shutdown(&self) {
        let _ = self.shutdown_tx.send(true);
    }

    pub fn resolve_dns_ip(&self, dns_port: u16) -> Result<FirewallConfig> {
        let ip = match self.dns_override_ip {
            Some(ip) => ip,
            None => IpAddr::from_str(self.creds.dns_server.trim()).with_context(|| {
                format!(
                    "dns_server '{}' is not an IP address; pass --dns-ip explicitly",
                    self.creds.dns_server
                )
            })?,
        };
        Ok(FirewallConfig::new(ip, dns_port).with_protected_ips(self.protected_ips.clone()))
    }

    pub async fn sync_policy(&self) -> Result<()> {
        let policy = self.api.cli_policy(&self.creds.device_token).await?;
        let enforcement = policy.enforcement_enabled;

        let fw_result = if enforcement {
            match self.resolve_dns_ip(policy.dns_port) {
                Ok(cfg) => self.firewall.apply(&cfg),
                Err(e) => Err(e),
            }
        } else {
            self.firewall.rollback()
        };

        let fw_status = self.firewall.status();
        let mut st = self.status.write().await;
        st.master_mode = policy.master_mode;
        st.override_mode = policy.override_mode;
        st.enforcement_enabled = enforcement;
        st.dns_port = policy.dns_port;
        st.firewall_active = fw_status.active;
        st.dns_locked = fw_status.dns_locked;
        st.last_policy_sync_utc = Some(Utc::now());

        match fw_result {
            Ok(()) => {
                st.last_error = None;
                info!(
                    enforcement_enabled = enforcement,
                    firewall_active = fw_status.active,
                    "Policy synced"
                );
                Ok(())
            }
            Err(e) => {
                st.last_error = Some(e.to_string());
                warn!(error = %e, "Firewall update failed during policy sync");
                Err(e)
            }
        }
    }

    pub async fn set_enforcement(&self, enabled: bool) -> Result<()> {
        let res = if enabled {
            let port = self.status.read().await.dns_port;
            let cfg = self.resolve_dns_ip(port)?;
            self.firewall.apply(&cfg)
        } else {
            self.firewall.rollback()
        };

        let fw_status = self.firewall.status();
        let mut st = self.status.write().await;
        st.enforcement_enabled = enabled;
        st.firewall_active = fw_status.active;
        st.dns_locked = fw_status.dns_locked;
        st.last_error = res.as_ref().err().map(ToString::to_string);
        res
    }

    pub async fn send_heartbeat(&self) -> Result<()> {
        let fw_status = self.firewall.status();
        let req = CliHeartbeatRequest {
            lan_ip: None,
            net_bird_ip: None,
            agent_version: Some(AGENT_VERSION.to_string()),
            firewall_active: fw_status.active,
            dns_locked: fw_status.dns_locked,
        };
        self.api
            .cli_heartbeat(&self.creds.device_token, &req)
            .await?;

        let mut st = self.status.write().await;
        st.firewall_active = fw_status.active;
        st.dns_locked = fw_status.dns_locked;
        st.last_heartbeat_utc = Some(Utc::now());
        Ok(())
    }

    /// Processes a single WebSocket event envelope.
    /// Returns `true` when the daemon must exit (e.g. `command.revoke`).
    pub async fn handle_ws_event(&self, env: WsEnvelope) -> bool {
        match env.event_type.as_str() {
            "command.sync_policy" => {
                info!("Received command.sync_policy");
                if let Err(e) = self.sync_policy().await {
                    warn!(error = %e, "Failed to sync policy after command.sync_policy");
                }
                false
            }
            "command.set_enforcement" => {
                match serde_json::from_value::<SetEnforcementPayload>(env.payload) {
                    Ok(p) => {
                        info!(enabled = p.enabled, "Received command.set_enforcement");
                        if let Err(e) = self.set_enforcement(p.enabled).await {
                            warn!(error = %e, "Failed to apply enforcement toggle");
                        }
                    }
                    Err(e) => warn!(error = %e, "Invalid command.set_enforcement payload"),
                }
                false
            }
            "command.revoke" => {
                warn!("Received command.revoke; rolling back firewall and wiping credentials");
                if let Err(e) = self.firewall.rollback() {
                    error!(error = %e, "Firewall rollback failed during revoke");
                }
                if let Err(e) = CliCredentials::remove(&self.config_dir) {
                    error!(error = %e, "Failed to delete credentials during revoke");
                }
                let mut st = self.status.write().await;
                st.running = false;
                st.firewall_active = false;
                st.dns_locked = false;
                st.enforcement_enabled = false;
                drop(st);
                self.request_shutdown();
                true
            }
            "mode.changed" => {
                if let Ok(p) = serde_json::from_value::<ModeChangedPayload>(env.payload) {
                    info!(master_mode = %p.master_mode, "Master mode changed");
                    self.status.write().await.master_mode = p.master_mode;
                    if let Err(e) = self.sync_policy().await {
                        warn!(error = %e, "Failed to re-sync policy after mode.changed");
                    }
                }
                false
            }
            _ => false,
        }
    }

    pub async fn handle_ipc_command(&self, cmd: IpcCommand) -> IpcResponse {
        match cmd {
            IpcCommand::Status => IpcResponse::ok_status(self.status().await),
            IpcCommand::SyncPolicy => match self.sync_policy().await {
                Ok(()) => IpcResponse::ok_message("policy synced", Some(self.status().await)),
                Err(e) => IpcResponse::error(e.to_string()),
            },
            IpcCommand::SetEnforcement { enabled } => match self.set_enforcement(enabled).await {
                Ok(()) => IpcResponse::ok_message(
                    format!("enforcement set to {enabled}"),
                    Some(self.status().await),
                ),
                Err(e) => IpcResponse::error(e.to_string()),
            },
            IpcCommand::Shutdown => {
                self.request_shutdown();
                IpcResponse::ok_message("shutdown requested", Some(self.status().await))
            }
        }
    }

    pub async fn run(self: Arc<Self>, ipc_endpoint: String) -> Result<()> {
        // Initial policy sync (non-fatal if server temporarily unreachable)
        if let Err(e) = self.sync_policy().await {
            warn!(error = %e, "Initial policy sync failed; will retry on timer/WS");
        }

        // Spawn WebSocket listener
        let (ws_tx, mut ws_rx) = mpsc::channel::<WsEnvelope>(128);
        let ws_cfg = WsClientConfig::new(
            self.creds.server_url.clone(),
            WsAuth::DeviceToken(self.creds.device_token.clone()),
        );
        let ws_shutdown = self.shutdown_rx.clone();
        tokio::spawn(async move {
            WsClient::new(ws_cfg).run(ws_tx, ws_shutdown).await;
        });

        // Spawn local IPC server
        let ipc_self = Arc::clone(&self);
        let ipc_shutdown = self.shutdown_rx.clone();
        tokio::spawn(async move {
            if let Err(e) = run_ipc_server(ipc_self, &ipc_endpoint, ipc_shutdown).await {
                warn!(error = %e, endpoint = %ipc_endpoint, "IPC server stopped");
            }
        });

        // Heartbeat timer
        let mut heartbeat_tick = tokio::time::interval(HEARTBEAT_INTERVAL);
        heartbeat_tick.set_missed_tick_behavior(tokio::time::MissedTickBehavior::Delay);
        let mut main_shutdown = self.shutdown_rx.clone();

        loop {
            tokio::select! {
                _ = heartbeat_tick.tick() => {
                    if let Err(e) = self.send_heartbeat().await {
                        warn!(error = %e, "Heartbeat failed");
                        self.status.write().await.last_error = Some(e.to_string());
                    }
                }
                maybe_env = ws_rx.recv() => {
                    if let Some(env) = maybe_env {
                        if self.handle_ws_event(env).await {
                            info!("Exiting daemon loop after revoke");
                            break;
                        }
                    }
                }
                changed = main_shutdown.changed() => {
                    if changed.is_err() || *main_shutdown.borrow() {
                        info!("Daemon shutting down");
                        break;
                    }
                }
            }
        }

        self.status.write().await.running = false;
        Ok(())
    }
}

async fn run_ipc_server(
    svc: Arc<DaemonService>,
    endpoint: &str,
    mut shutdown_rx: watch::Receiver<bool>,
) -> Result<()> {
    #[cfg(unix)]
    {
        use std::fs;
        use std::path::Path;
        let path = Path::new(endpoint);
        if let Some(parent) = path.parent() {
            fs::create_dir_all(parent).ok();
        }
        if path.exists() {
            let _ = fs::remove_file(path);
        }
        let listener = tokio::net::UnixListener::bind(path)
            .with_context(|| format!("failed to bind Unix IPC socket {}", path.display()))?;
        info!(socket = %path.display(), "IPC server listening");

        loop {
            tokio::select! {
                accepted = listener.accept() => {
                    match accepted {
                        Ok((stream, _)) => {
                            let s = Arc::clone(&svc);
                            tokio::spawn(async move {
                                let _ = serve_ipc_stream(s, stream).await;
                            });
                        }
                        Err(e) => warn!(error = %e, "IPC accept error"),
                    }
                }
                changed = shutdown_rx.changed() => {
                    if changed.is_err() || *shutdown_rx.borrow() {
                        let _ = fs::remove_file(path);
                        break;
                    }
                }
            }
        }
        Ok(())
    }

    #[cfg(windows)]
    {
        let listener = tokio::net::TcpListener::bind(endpoint)
            .await
            .with_context(|| format!("failed to bind Windows loopback IPC {endpoint}"))?;
        info!(endpoint, "IPC TCP loopback server listening");

        loop {
            tokio::select! {
                accepted = listener.accept() => {
                    match accepted {
                        Ok((stream, _)) => {
                            let s = Arc::clone(&svc);
                            tokio::spawn(async move {
                                let _ = serve_ipc_stream(s, stream).await;
                            });
                        }
                        Err(e) => warn!(error = %e, "IPC accept error"),
                    }
                }
                changed = shutdown_rx.changed() => {
                    if changed.is_err() || *shutdown_rx.borrow() {
                        break;
                    }
                }
            }
        }
        Ok(())
    }
}

async fn serve_ipc_stream<S>(svc: Arc<DaemonService>, stream: S) -> Result<()>
where
    S: tokio::io::AsyncRead + tokio::io::AsyncWrite + Unpin,
{
    let (read_half, mut write_half) = tokio::io::split(stream);
    let mut reader = BufReader::new(read_half);
    let mut line = String::new();
    let n = reader.read_line(&mut line).await?;
    if n == 0 {
        return Ok(());
    }

    let response = match serde_json::from_str::<IpcCommand>(&line) {
        Ok(cmd) => svc.handle_ipc_command(cmd).await,
        Err(e) => IpcResponse::error(format!("invalid IPC command: {e}")),
    };

    let mut out = serde_json::to_string(&response)?;
    out.push('\n');
    write_half.write_all(out.as_bytes()).await?;
    write_half.flush().await?;
    Ok(())
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::firewall::MockFirewallDriver;
    use serde_json::json;
    use uuid::Uuid;
    use wiremock::matchers::{header, method, path};
    use wiremock::{Mock, MockServer, ResponseTemplate};

    fn sample_creds(dir: &std::path::Path, server_url: &str) -> CliCredentials {
        let creds = CliCredentials {
            server_url: server_url.to_string(),
            device_id: Uuid::new_v4(),
            device_token: "nm_dt_test_token".to_string(),
            device_name: "server-test-01".to_string(),
            dns_server: "192.0.2.10".to_string(),
            dns_port: 53,
            override_mode: "Strict".to_string(),
            firewall_enabled: true,
            applied_presets: vec![],
            enrolled_at_utc: Some(Utc::now()),
        };
        creds.save(dir).unwrap();
        creds
    }

    #[tokio::test]
    async fn sync_policy_set_enforcement_and_revoke_wipe_and_rollback() {
        let server = MockServer::start().await;
        let dir = tempfile::tempdir().unwrap();
        let creds = sample_creds(dir.path(), &server.uri());
        let dev_id = creds.device_id;

        Mock::given(method("GET"))
            .and(path("/api/v1/cli/policy"))
            .and(header("x-device-token", "nm_dt_test_token"))
            .respond_with(ResponseTemplate::new(200).set_body_json(json!({
                "deviceId": dev_id,
                "masterMode": "Strict",
                "overrideMode": "Strict",
                "maintenanceBypassUntilUtc": null,
                "enforcementEnabled": true,
                "dnsPort": 53,
                "protectedDomains": [],
                "blockedDohHostnames": ["dns.google"],
                "activeRules": []
            })))
            .mount(&server)
            .await;

        let mock_fw = Arc::new(MockFirewallDriver::new());
        let api = ApiClient::new(server.uri()).unwrap();
        let svc = DaemonService::new(
            api,
            mock_fw.clone(),
            dir.path().to_path_buf(),
            creds,
            None,
            vec![],
        );

        // command.sync_policy applies firewall
        let should_exit = svc
            .handle_ws_event(WsEnvelope {
                event_type: "command.sync_policy".to_string(),
                timestamp_utc: Utc::now(),
                device_id: Some(dev_id),
                owner_user_id: None,
                payload: json!({ "reason": "admin_requested" }),
            })
            .await;
        assert!(!should_exit);
        assert!(mock_fw.is_active());
        assert_eq!(mock_fw.apply_count(), 1);

        // command.set_enforcement(false) rolls back firewall
        let should_exit = svc
            .handle_ws_event(WsEnvelope {
                event_type: "command.set_enforcement".to_string(),
                timestamp_utc: Utc::now(),
                device_id: Some(dev_id),
                owner_user_id: None,
                payload: json!({ "enabled": false }),
            })
            .await;
        assert!(!should_exit);
        assert!(!mock_fw.is_active());
        assert_eq!(mock_fw.rollback_count(), 1);

        // command.revoke rolls back firewall, wipes credentials.json, and signals exit
        assert!(CliCredentials::credentials_path(dir.path()).exists());
        let should_exit = svc
            .handle_ws_event(WsEnvelope {
                event_type: "command.revoke".to_string(),
                timestamp_utc: Utc::now(),
                device_id: Some(dev_id),
                owner_user_id: None,
                payload: json!({ "reason": "revoked_by_admin" }),
            })
            .await;
        assert!(should_exit);
        assert!(!mock_fw.is_active());
        assert_eq!(mock_fw.rollback_count(), 2);
        assert!(
            !CliCredentials::credentials_path(dir.path()).exists(),
            "credentials.json must be wiped on command.revoke"
        );
        assert!(!svc.status().await.running);
    }

    #[tokio::test]
    async fn ipc_status_and_enforcement_commands() {
        let server = MockServer::start().await;
        let dir = tempfile::tempdir().unwrap();
        let creds = sample_creds(dir.path(), &server.uri());
        let mock_fw = Arc::new(MockFirewallDriver::new());
        let api = ApiClient::new(server.uri()).unwrap();
        let svc = DaemonService::new(
            api,
            mock_fw.clone(),
            dir.path().to_path_buf(),
            creds,
            None,
            vec![],
        );

        let r1 = svc
            .handle_ipc_command(IpcCommand::SetEnforcement { enabled: true })
            .await;
        assert!(r1.ok);
        assert!(mock_fw.is_active());

        let r2 = svc.handle_ipc_command(IpcCommand::Status).await;
        assert!(r2.ok);
        let st = r2.status.unwrap();
        assert!(st.firewall_active && st.dns_locked);
    }
}
