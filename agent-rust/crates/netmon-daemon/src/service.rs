use std::net::IpAddr;
use std::path::PathBuf;
use std::str::FromStr;
use std::sync::atomic::{AtomicBool, Ordering};
use std::sync::Arc;
use std::time::Duration;

use anyhow::{Context, Result};
use chrono::Utc;
use netmon_core::{
    read_bounded_line, ApiClient, CliCredentials, CliHeartbeatRequest, DaemonStatus, IpcCommand,
    IpcEnvelope, IpcResponse, ModeChangedPayload, SetEnforcementPayload, WsAuth, WsClient,
    WsClientConfig, WsEnvelope, IPC_IO_TIMEOUT, MAX_IPC_LINE_BYTES,
};
use tokio::io::AsyncWriteExt;
use tokio::sync::{mpsc, watch, Mutex, RwLock, Semaphore};
use tracing::{error, info, warn};

use crate::firewall::{default_doh_ips, FirewallConfig, FirewallDriver};

pub const HEARTBEAT_INTERVAL: Duration = Duration::from_secs(30);
pub const MAX_IPC_CONNECTIONS: usize = 16;
pub const AGENT_VERSION: &str = env!("CARGO_PKG_VERSION");

pub struct DaemonService {
    api: ApiClient,
    firewall: Arc<dyn FirewallDriver>,
    config_dir: PathBuf,
    creds: CliCredentials,
    status: Arc<RwLock<DaemonStatus>>,
    firewall_lock: Arc<Mutex<()>>,
    revoked: AtomicBool,
    dns_override_ip: Option<IpAddr>,
    protected_ips: Vec<IpAddr>,
    last_resolved_doh_ips: RwLock<Vec<IpAddr>>,
    last_resolved_protected_ips: RwLock<Vec<IpAddr>>,
    allow_insecure_http: bool,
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
        let allow_insecure_http = api.allow_insecure_http();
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
            firewall_lock: Arc::new(Mutex::new(())),
            revoked: AtomicBool::new(false),
            dns_override_ip,
            protected_ips,
            last_resolved_doh_ips: RwLock::new(default_doh_ips()),
            last_resolved_protected_ips: RwLock::new(Vec::new()),
            allow_insecure_http,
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

    async fn resolve_hostnames_to_ips(hostnames: &[String]) -> Vec<IpAddr> {
        let mut resolved = Vec::new();
        for raw in hostnames {
            let clean = raw.trim().trim_start_matches("*.").trim_matches('.');
            if clean.is_empty() {
                continue;
            }
            if let Ok(ip) = IpAddr::from_str(clean) {
                if !ip.is_loopback() && !ip.is_unspecified() && !ip.is_multicast() {
                    resolved.push(ip);
                }
                continue;
            }
            if let Ok(Ok(addrs)) = tokio::time::timeout(
                Duration::from_secs(2),
                tokio::net::lookup_host((clean, 443)),
            )
            .await
            {
                for addr in addrs {
                    let ip = addr.ip();
                    if !ip.is_loopback() && !ip.is_unspecified() && !ip.is_multicast() {
                        resolved.push(ip);
                    }
                }
            }
        }
        resolved.sort_unstable();
        resolved.dedup();
        resolved.truncate(128);
        resolved
    }

    async fn apply_firewall_blocking(&self, cfg: FirewallConfig) -> Result<()> {
        let fw = Arc::clone(&self.firewall);
        tokio::task::spawn_blocking(move || fw.apply(&cfg))
            .await
            .context("firewall apply task panicked")?
    }

    async fn rollback_firewall_blocking(&self) -> Result<()> {
        let fw = Arc::clone(&self.firewall);
        tokio::task::spawn_blocking(move || fw.rollback())
            .await
            .context("firewall rollback task panicked")?
    }

    async fn build_firewall_config(&self, dns_port: u16) -> Result<FirewallConfig> {
        let mut merged_protected = self.protected_ips.clone();
        merged_protected.extend(self.last_resolved_protected_ips.read().await.iter().copied());
        merged_protected.sort_unstable();
        merged_protected.dedup();

        let mut merged_doh = default_doh_ips();
        merged_doh.extend(self.last_resolved_doh_ips.read().await.iter().copied());
        merged_doh.sort_unstable();
        merged_doh.dedup();

        Ok(self
            .resolve_dns_ip(dns_port)?
            .with_protected_ips(merged_protected)
            .with_doh_block_ips(merged_doh))
    }

    pub async fn sync_policy(&self) -> Result<()> {
        if self.revoked.load(Ordering::SeqCst) {
            return Ok(());
        }

        let policy = self.api.cli_policy(&self.creds.device_token).await?;
        let enforcement = policy.enforcement_enabled;

        // Resolve dynamic protected & DoH hostnames (clearing when removed, preserving prior sets on DNS outage)
        if policy.protected_domains.is_empty() {
            self.last_resolved_protected_ips.write().await.clear();
        } else {
            let newly = Self::resolve_hostnames_to_ips(&policy.protected_domains).await;
            if !newly.is_empty() {
                *self.last_resolved_protected_ips.write().await = newly;
            }
        }

        if policy.blocked_doh_hostnames.is_empty() {
            self.last_resolved_doh_ips.write().await.clear();
        } else {
            let newly = Self::resolve_hostnames_to_ips(&policy.blocked_doh_hostnames).await;
            if !newly.is_empty() {
                *self.last_resolved_doh_ips.write().await = newly;
            }
        }

        // Serialize firewall state transitions so concurrent sync/set_enforcement/revoke cannot race
        let _guard = self.firewall_lock.lock().await;
        if self.revoked.load(Ordering::SeqCst) {
            return Ok(());
        }

        let fw_result = if enforcement {
            match self.build_firewall_config(policy.dns_port).await {
                Ok(cfg) => self.apply_firewall_blocking(cfg).await,
                Err(e) => Err(e),
            }
        } else {
            self.rollback_firewall_blocking().await
        };

        let fw_status = self.firewall.status();
        let mut st = self.status.write().await;
        st.master_mode = policy.master_mode;
        st.override_mode = policy.override_mode;
        st.enforcement_enabled = enforcement;
        st.dns_port = policy.dns_port;
        st.firewall_active = fw_status.active;
        st.dns_locked = fw_status.dns_locked;

        match fw_result {
            Ok(()) => {
                st.last_policy_sync_utc = Some(Utc::now());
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
        let _guard = self.firewall_lock.lock().await;
        if self.revoked.load(Ordering::SeqCst) {
            anyhow::bail!("device has been revoked");
        }

        let res = if enabled {
            let port = self.status.read().await.dns_port;
            let cfg = self.build_firewall_config(port).await?;
            self.apply_firewall_blocking(cfg).await
        } else {
            self.rollback_firewall_blocking().await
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
        // Defense-in-depth: ignore targeted command envelopes addressed to a different device
        if env.event_type.starts_with("command.") {
            if let Some(target_id) = env.device_id {
                if target_id != self.creds.device_id {
                    warn!(target = %target_id, self_id = %self.creds.device_id, event = %env.event_type, "Ignoring command addressed to another device");
                    return false;
                }
            }
        }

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
                self.revoked.store(true, Ordering::SeqCst);
                let _guard = self.firewall_lock.lock().await;
                if let Err(e) = self.rollback_firewall_blocking().await {
                    error!(error = %e, "Firewall rollback failed during revoke");
                }
                if let Err(e) = CliCredentials::remove(&self.config_dir) {
                    error!(error = %e, "Failed to delete credentials during revoke");
                }
                let _ = std::fs::remove_file(self.config_dir.join(netmon_core::IPC_TOKEN_FILE_NAME));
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
        self.handle_ipc_command_with_auth(cmd, true).await
    }

    pub async fn handle_ipc_command_with_auth(
        &self,
        cmd: IpcCommand,
        allow_mutating: bool,
    ) -> IpcResponse {
        if cmd.is_mutating() && !allow_mutating {
            return IpcResponse::error("permission denied: mutating IPC commands require root/administrator privileges");
        }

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
        // Initial policy sync (non-fatal; retried on heartbeat tick and WS reconnect)
        let mut needs_sync = self.sync_policy().await.is_err();
        if needs_sync {
            warn!("Initial policy sync failed; will retry on heartbeat timer and WS reconnect");
        }

        // Spawn WebSocket listener with connection-state tracking
        let (ws_tx, mut ws_rx) = mpsc::channel::<WsEnvelope>(128);
        let (ws_conn_tx, mut ws_conn_rx) = watch::channel(false);
        let ws_cfg = WsClientConfig::new(
            self.creds.server_url.clone(),
            WsAuth::DeviceToken(self.creds.device_token.clone()),
        )
        .with_allow_insecure_http(self.allow_insecure_http)
        .with_device_id(self.creds.device_id);
        let ws_shutdown = self.shutdown_rx.clone();
        tokio::spawn(async move {
            WsClient::new(ws_cfg)
                .run_with_status(ws_tx, ws_shutdown, Some(ws_conn_tx))
                .await;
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
        let mut ws_closed = false;

        loop {
            tokio::select! {
                _ = heartbeat_tick.tick() => {
                    if needs_sync || self.status.read().await.last_policy_sync_utc.is_none() {
                        match self.sync_policy().await {
                            Ok(()) => needs_sync = false,
                            Err(e) => warn!(error = %e, "Retry policy sync failed"),
                        }
                    }
                    if let Err(e) = self.send_heartbeat().await {
                        warn!(error = %e, "Heartbeat failed");
                        self.status.write().await.last_error = Some(e.to_string());
                    }
                }
                conn_changed = ws_conn_rx.changed() => {
                    if conn_changed.is_ok() && *ws_conn_rx.borrow() {
                        if let Err(e) = self.sync_policy().await {
                            warn!(error = %e, "Policy sync after WS connect failed");
                            needs_sync = true;
                        } else {
                            needs_sync = false;
                        }
                    }
                }
                maybe_env = ws_rx.recv(), if !ws_closed => {
                    match maybe_env {
                        Some(env) => {
                            if self.handle_ws_event(env).await {
                                info!("Exiting daemon loop after revoke");
                                break;
                            }
                        }
                        None => {
                            ws_closed = true;
                            warn!("WebSocket event channel closed; stopping WS receiver branch");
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
    let conn_limit = Arc::new(Semaphore::new(MAX_IPC_CONNECTIONS));

    #[cfg(unix)]
    {
        use std::fs;
        use std::os::unix::fs::{MetadataExt, PermissionsExt};
        use std::path::Path;

        let path = Path::new(endpoint);
        if let Some(parent) = path.parent() {
            fs::create_dir_all(parent).ok();
            let _ = fs::set_permissions(parent, fs::Permissions::from_mode(0o750));
            if let Ok(meta) = fs::symlink_metadata(parent) {
                let mode = meta.mode() & 0o777;
                if mode & 0o002 != 0 {
                    anyhow::bail!(
                        "Refusing to create IPC socket in world-writable directory {}",
                        parent.display()
                    );
                }
            }
        }

        // Only remove an existing entry if it is actually a Unix socket (never follow symlinks)
        if let Ok(meta) = fs::symlink_metadata(path) {
            use std::os::unix::fs::FileTypeExt;
            if !meta.file_type().is_socket() {
                anyhow::bail!(
                    "Refusing to overwrite non-socket file at IPC path {}",
                    path.display()
                );
            }
            fs::remove_file(path)?;
        }

        let listener = tokio::net::UnixListener::bind(path)
            .with_context(|| format!("failed to bind Unix IPC socket {}", path.display()))?;
        fs::set_permissions(path, fs::Permissions::from_mode(0o660))
            .with_context(|| format!("failed to set 0660 mode on {}", path.display()))?;

        let daemon_uid = fs::symlink_metadata(path).map(|m| m.uid()).unwrap_or(0);
        info!(socket = %path.display(), "IPC server listening");

        loop {
            tokio::select! {
                accepted = listener.accept() => {
                    match accepted {
                        Ok((stream, _)) => {
                            let Ok(permit) = Arc::clone(&conn_limit).try_acquire_owned() else {
                                warn!("Dropping IPC connection: concurrency limit reached");
                                continue;
                            };
                            let allow_mutating = stream
                                .peer_cred()
                                .map(|c| c.uid() == 0 || c.uid() == daemon_uid)
                                .unwrap_or(false);
                            let s = Arc::clone(&svc);
                            tokio::spawn(async move {
                                let _permit = permit;
                                let _ = serve_ipc_stream(s, stream, allow_mutating, None).await;
                            });
                        }
                        Err(e) => warn!(error = %e, "IPC accept error"),
                    }
                }
                changed = shutdown_rx.changed() => {
                    if changed.is_err() || *shutdown_rx.borrow() {
                        if let Ok(meta) = fs::symlink_metadata(path) {
                            use std::os::unix::fs::FileTypeExt;
                            if meta.file_type().is_socket() {
                                let _ = fs::remove_file(path);
                            }
                        }
                        break;
                    }
                }
            }
        }
        Ok(())
    }

    #[cfg(windows)]
    {
        use tokio::net::windows::named_pipe::ServerOptions;

        let token_path = svc.config_dir.join(netmon_core::IPC_TOKEN_FILE_NAME);
        let ipc_token: Option<Arc<str>> = {
            let tok = netmon_core::generate_ipc_token();
            match netmon_core::save_secret_bytes(&token_path, tok.as_bytes()) {
                Ok(()) => Some(Arc::from(tok)),
                Err(e) => {
                    warn!(
                        error = %e,
                        path = %token_path.display(),
                        "Failed to write Windows IPC auth token; mutating IPC commands will fail closed"
                    );
                    None
                }
            }
        };

        let mut server = ServerOptions::new()
            .first_pipe_instance(true)
            .reject_remote_clients(true)
            .create(endpoint)
            .with_context(|| format!("failed to create Windows named pipe {endpoint}"))?;
        info!(endpoint, "IPC Windows named pipe server listening");

        loop {
            tokio::select! {
                res = server.connect() => {
                    match res {
                        Ok(()) => {
                            let connected = server;
                            server = ServerOptions::new()
                                .reject_remote_clients(true)
                                .create(endpoint)
                                .with_context(|| format!("failed to recreate Windows named pipe {endpoint}"))?;

                            let Ok(permit) = Arc::clone(&conn_limit).try_acquire_owned() else {
                                warn!("Dropping IPC connection: concurrency limit reached");
                                continue;
                            };
                            let s = Arc::clone(&svc);
                            let expected = ipc_token.clone();
                            tokio::spawn(async move {
                                let _permit = permit;
                                // Require per-boot ACL-protected IPC token for mutating commands (fail closed if missing)
                                let _ = serve_ipc_stream(s, connected, false, expected).await;
                            });
                        }
                        Err(e) => warn!(error = %e, "IPC named pipe connect error"),
                    }
                }
                changed = shutdown_rx.changed() => {
                    if changed.is_err() || *shutdown_rx.borrow() {
                        let _ = std::fs::remove_file(&token_path);
                        break;
                    }
                }
            }
        }
        Ok(())
    }
}

async fn serve_ipc_stream<S>(
    svc: Arc<DaemonService>,
    stream: S,
    peer_allow_mutating: bool,
    expected_token: Option<Arc<str>>,
) -> Result<()>
where
    S: tokio::io::AsyncRead + tokio::io::AsyncWrite + Unpin,
{
    let (read_half, mut write_half) = tokio::io::split(stream);
    let Some(line) = read_bounded_line(read_half, MAX_IPC_LINE_BYTES).await? else {
        return Ok(());
    };

    let response = match serde_json::from_str::<IpcEnvelope>(&line) {
        Ok(env) => {
            let allow_mutating = peer_allow_mutating
                || match (expected_token.as_deref(), env.auth_token.as_deref()) {
                    (Some(expected), Some(provided)) => {
                        netmon_core::constant_time_eq(expected.as_bytes(), provided.as_bytes())
                    }
                    _ => false,
                };
            svc.handle_ipc_command_with_auth(env.command, allow_mutating)
                .await
        }
        Err(e) => IpcResponse::error(format!("invalid IPC command: {e}")),
    };

    let mut out = serde_json::to_string(&response)?;
    out.push('\n');
    tokio::time::timeout(IPC_IO_TIMEOUT, write_half.write_all(out.as_bytes()))
        .await
        .context("IPC response write timed out")??;
    tokio::time::timeout(IPC_IO_TIMEOUT, write_half.flush())
        .await
        .context("IPC response flush timed out")??;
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

        // Targeted command for a different device MUST be ignored
        let wrong_exit = svc
            .handle_ws_event(WsEnvelope {
                event_type: "command.revoke".to_string(),
                timestamp_utc: Utc::now(),
                device_id: Some(Uuid::new_v4()),
                owner_user_id: None,
                payload: json!({ "reason": "wrong_target" }),
            })
            .await;
        assert!(!wrong_exit);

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
        assert!(!CliCredentials::credentials_path(dir.path()).exists());
        assert!(!svc.status().await.running);

        // After revoke, set_enforcement MUST fail
        assert!(svc.set_enforcement(true).await.is_err());
    }

    #[tokio::test]
    async fn ipc_status_and_authorization_enforcement() {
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

        // Unprivileged peer can read Status but CANNOT disable enforcement or shutdown
        assert!(svc.handle_ipc_command_with_auth(IpcCommand::Status, false).await.ok);
        let denied = svc
            .handle_ipc_command_with_auth(IpcCommand::SetEnforcement { enabled: false }, false)
            .await;
        assert!(!denied.ok);
        assert!(denied.message.unwrap().contains("permission denied"));

        let r1 = svc
            .handle_ipc_command_with_auth(IpcCommand::SetEnforcement { enabled: true }, true)
            .await;
        assert!(r1.ok);
        assert!(mock_fw.is_active());
    }

    #[tokio::test]
    async fn set_enforcement_preserves_resolved_protected_and_doh_ips() {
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
            vec![IpAddr::from_str("100.64.0.1").unwrap()],
        );

        let dynamic_protected = IpAddr::from_str("203.0.113.10").unwrap();
        let dynamic_doh = IpAddr::from_str("198.51.100.53").unwrap();
        *svc.last_resolved_protected_ips.write().await = vec![dynamic_protected];
        svc.last_resolved_doh_ips.write().await.push(dynamic_doh);

        svc.set_enforcement(true).await.unwrap();
        let cfg = mock_fw.last_config().expect("firewall config must be recorded");
        assert!(cfg.protected_ips.contains(&dynamic_protected));
        assert!(cfg.doh_block_ips.contains(&dynamic_doh));
    }
}
