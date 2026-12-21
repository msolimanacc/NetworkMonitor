use std::fmt;
use std::path::PathBuf;
use std::time::Duration;

use anyhow::{Context, Result};
use chrono::{DateTime, Utc};
use serde::{Deserialize, Serialize};
use tokio::io::{AsyncBufReadExt, AsyncReadExt, AsyncWriteExt, BufReader};
use uuid::Uuid;

#[cfg(unix)]
pub const DEFAULT_IPC_PATH: &str = "/run/netmon/daemon.sock";
#[cfg(windows)]
pub const DEFAULT_IPC_PATH: &str = r"\\.\pipe\NetworkMonitorDaemon";

pub const IPC_TOKEN_FILE_NAME: &str = "ipc.token";
pub const MAX_IPC_LINE_BYTES: usize = 16 * 1024;
pub const IPC_IO_TIMEOUT: Duration = Duration::from_secs(5);

pub fn default_ipc_token_path() -> PathBuf {
    crate::config::default_cli_config_dir().join(IPC_TOKEN_FILE_NAME)
}

/// Generates a 256-bit random hex IPC auth token using the OS CSPRNG.
pub fn generate_ipc_token() -> String {
    format!("{}{}", Uuid::new_v4().simple(), Uuid::new_v4().simple())
}

/// Constant-time byte slice equality check for token verification.
pub fn constant_time_eq(a: &[u8], b: &[u8]) -> bool {
    if a.len() != b.len() {
        return false;
    }
    let mut diff = 0u8;
    for (x, y) in a.iter().zip(b.iter()) {
        diff |= x ^ y;
    }
    diff == 0
}

#[derive(Debug, Clone, Serialize, Deserialize, PartialEq, Eq)]
#[serde(rename_all = "camelCase")]
pub struct DaemonStatus {
    pub running: bool,
    pub firewall_active: bool,
    pub dns_locked: bool,
    pub enforcement_enabled: bool,
    pub master_mode: String,
    pub override_mode: String,
    pub dns_server: Option<String>,
    pub dns_port: u16,
    pub device_id: Option<Uuid>,
    pub last_heartbeat_utc: Option<DateTime<Utc>>,
    pub last_policy_sync_utc: Option<DateTime<Utc>>,
    pub last_error: Option<String>,
}

impl Default for DaemonStatus {
    fn default() -> Self {
        Self {
            running: false,
            firewall_active: false,
            dns_locked: false,
            enforcement_enabled: false,
            master_mode: "Unknown".to_string(),
            override_mode: "Unknown".to_string(),
            dns_server: None,
            dns_port: 53,
            device_id: None,
            last_heartbeat_utc: None,
            last_policy_sync_utc: None,
            last_error: None,
        }
    }
}

#[derive(Debug, Clone, Serialize, Deserialize, PartialEq, Eq)]
#[serde(tag = "command", rename_all = "camelCase")]
pub enum IpcCommand {
    Status,
    SyncPolicy,
    SetEnforcement { enabled: bool },
    Shutdown,
}

impl IpcCommand {
    pub fn is_mutating(&self) -> bool {
        !matches!(self, Self::Status)
    }
}

/// Wire envelope for IPC commands, optionally carrying a local auth token
/// (used on Windows Named Pipes where peer UID credentials are not checked).
/// Backwards-compatible with plain `IpcCommand` JSON when `authToken` is absent.
#[derive(Clone, Serialize, Deserialize, PartialEq, Eq)]
#[serde(rename_all = "camelCase")]
pub struct IpcEnvelope {
    #[serde(flatten)]
    pub command: IpcCommand,
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub auth_token: Option<String>,
}

impl fmt::Debug for IpcEnvelope {
    fn fmt(&self, f: &mut fmt::Formatter<'_>) -> fmt::Result {
        f.debug_struct("IpcEnvelope")
            .field("command", &self.command)
            .field(
                "auth_token",
                &self.auth_token.as_ref().map(|_| "[REDACTED]"),
            )
            .finish()
    }
}

#[derive(Debug, Clone, Serialize, Deserialize, PartialEq, Eq)]
#[serde(rename_all = "camelCase")]
pub struct IpcResponse {
    pub ok: bool,
    #[serde(default)]
    pub message: Option<String>,
    #[serde(default)]
    pub status: Option<DaemonStatus>,
}

impl IpcResponse {
    pub fn ok_status(status: DaemonStatus) -> Self {
        Self {
            ok: true,
            message: None,
            status: Some(status),
        }
    }

    pub fn ok_message(message: impl Into<String>, status: Option<DaemonStatus>) -> Self {
        Self {
            ok: true,
            message: Some(message.into()),
            status,
        }
    }

    pub fn error(message: impl Into<String>) -> Self {
        Self {
            ok: false,
            message: Some(message.into()),
            status: None,
        }
    }
}

#[derive(Debug, Clone)]
pub struct IpcClient {
    endpoint: String,
    token_path: Option<PathBuf>,
}

impl IpcClient {
    pub fn new(endpoint: impl Into<String>) -> Self {
        Self {
            endpoint: endpoint.into(),
            token_path: None,
        }
    }

    pub fn with_token_path(mut self, path: impl Into<PathBuf>) -> Self {
        self.token_path = Some(path.into());
        self
    }

    pub fn default_client() -> Self {
        Self::new(DEFAULT_IPC_PATH)
    }

    pub fn endpoint(&self) -> &str {
        &self.endpoint
    }

    pub async fn send(&self, cmd: &IpcCommand) -> Result<IpcResponse> {
        let token_path = self
            .token_path
            .clone()
            .unwrap_or_else(default_ipc_token_path);
        let auth_token = std::fs::read_to_string(token_path)
            .ok()
            .map(|s| s.trim().to_string())
            .filter(|s| !s.is_empty());
        let env = IpcEnvelope {
            command: cmd.clone(),
            auth_token,
        };
        let mut line = serde_json::to_string(&env).context("failed to serialize IPC command")?;
        line.push('\n');

        #[cfg(unix)]
        let response_line = {
            let stream = tokio::time::timeout(
                IPC_IO_TIMEOUT,
                tokio::net::UnixStream::connect(&self.endpoint),
            )
            .await
            .context("timed out connecting to daemon socket")?
            .with_context(|| format!("failed to connect to daemon socket {}", self.endpoint))?;
            round_trip_stream(stream, &line).await?
        };

        #[cfg(windows)]
        let response_line = {
            let stream = tokio::net::windows::named_pipe::ClientOptions::new()
                .open(&self.endpoint)
                .with_context(|| {
                    format!("failed to connect to daemon named pipe {}", self.endpoint)
                })?;
            round_trip_stream(stream, &line).await?
        };

        serde_json::from_str(&response_line).context("failed to parse daemon IPC response")
    }
}

pub async fn read_bounded_line<R>(reader: R, max_bytes: usize) -> Result<Option<String>>
where
    R: tokio::io::AsyncRead + Unpin,
{
    let mut limited = BufReader::new(reader.take((max_bytes as u64) + 1));
    let mut line = String::new();
    let n = tokio::time::timeout(IPC_IO_TIMEOUT, limited.read_line(&mut line))
        .await
        .context("IPC read timed out")?
        .context("IPC read failed")?;
    if n == 0 {
        return Ok(None);
    }
    if line.len() > max_bytes {
        anyhow::bail!("IPC message exceeds maximum size of {max_bytes} bytes");
    }
    Ok(Some(line))
}

pub async fn round_trip_stream<S>(stream: S, payload: &str) -> Result<String>
where
    S: tokio::io::AsyncRead + tokio::io::AsyncWrite + Unpin,
{
    let (read_half, mut write_half) = tokio::io::split(stream);
    tokio::time::timeout(IPC_IO_TIMEOUT, write_half.write_all(payload.as_bytes()))
        .await
        .context("IPC write timed out")?
        .context("failed to write IPC request")?;
    tokio::time::timeout(IPC_IO_TIMEOUT, write_half.flush())
        .await
        .context("IPC flush timed out")?
        .context("failed to flush IPC request")?;

    read_bounded_line(read_half, MAX_IPC_LINE_BYTES)
        .await?
        .ok_or_else(|| anyhow::anyhow!("daemon closed IPC connection without responding"))
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn ipc_command_json_lines_roundtrip() {
        let cmd = IpcCommand::SetEnforcement { enabled: false };
        let json = serde_json::to_string(&cmd).unwrap();
        assert!(json.contains("\"command\":\"setEnforcement\""));
        assert!(cmd.is_mutating());
        assert!(!IpcCommand::Status.is_mutating());
        let decoded: IpcCommand = serde_json::from_str(&json).unwrap();
        assert_eq!(decoded, cmd);
    }

    #[test]
    fn ipc_envelope_roundtrip_and_token_redaction() {
        let token = generate_ipc_token();
        assert_eq!(token.len(), 64);

        let env = IpcEnvelope {
            command: IpcCommand::SetEnforcement { enabled: true },
            auth_token: Some(token.clone()),
        };
        let dbg = format!("{env:?}");
        assert!(!dbg.contains(&token));
        assert!(dbg.contains("[REDACTED]"));

        let json = serde_json::to_string(&env).unwrap();
        assert!(json.contains("\"authToken\""));
        let decoded: IpcEnvelope = serde_json::from_str(&json).unwrap();
        assert_eq!(decoded, env);

        // Plain IpcCommand JSON without authToken deserializes cleanly
        let plain = r#"{"command":"status"}"#;
        let plain_env: IpcEnvelope = serde_json::from_str(plain).unwrap();
        assert_eq!(plain_env.command, IpcCommand::Status);
        assert!(plain_env.auth_token.is_none());

        assert!(constant_time_eq(b"secret-token", b"secret-token"));
        assert!(!constant_time_eq(b"secret-token", b"secret-tokeN"));
        assert!(!constant_time_eq(b"short", b"longer"));
    }

    #[tokio::test]
    async fn read_bounded_line_rejects_oversized_payload() {
        let huge = "a".repeat(MAX_IPC_LINE_BYTES + 128);
        let err = read_bounded_line(huge.as_bytes(), MAX_IPC_LINE_BYTES)
            .await
            .unwrap_err();
        assert!(err.to_string().contains("maximum size"));
    }

    #[cfg(unix)]
    #[tokio::test]
    async fn unix_ipc_roundtrip_works() {
        let dir = tempfile::tempdir().unwrap();
        let sock_path = dir.path().join("daemon.sock");
        let listener = tokio::net::UnixListener::bind(&sock_path).unwrap();

        let server = tokio::spawn(async move {
            let (stream, _) = listener.accept().await.unwrap();
            let (read_half, mut write_half) = tokio::io::split(stream);
            let line = read_bounded_line(read_half, MAX_IPC_LINE_BYTES)
                .await
                .unwrap()
                .unwrap();
            let cmd: IpcCommand = serde_json::from_str(&line).unwrap();
            assert_eq!(cmd, IpcCommand::Status);

            let resp = IpcResponse::ok_status(DaemonStatus {
                running: true,
                firewall_active: true,
                dns_locked: true,
                enforcement_enabled: true,
                master_mode: "Strict".to_string(),
                override_mode: "Strict".to_string(),
                ..DaemonStatus::default()
            });
            let mut out = serde_json::to_string(&resp).unwrap();
            out.push('\n');
            write_half.write_all(out.as_bytes()).await.unwrap();
            write_half.flush().await.unwrap();
        });

        let client = IpcClient::new(sock_path.to_string_lossy().to_string());
        let resp = client.send(&IpcCommand::Status).await.unwrap();
        assert!(resp.ok);
        let status = resp.status.unwrap();
        assert!(status.running && status.firewall_active && status.dns_locked);
        server.await.unwrap();
    }

    #[cfg(unix)]
    #[tokio::test]
    async fn unix_ipc_sends_custom_token_path() {
        let dir = tempfile::tempdir().unwrap();
        let token_path = dir.path().join("ipc.token");
        std::fs::write(&token_path, "custom-boot-token-123\n").unwrap();
        let sock_path = dir.path().join("daemon.sock");
        let listener = tokio::net::UnixListener::bind(&sock_path).unwrap();

        let server = tokio::spawn(async move {
            let (stream, _) = listener.accept().await.unwrap();
            let (read_half, mut write_half) = tokio::io::split(stream);
            let line = read_bounded_line(read_half, MAX_IPC_LINE_BYTES)
                .await
                .unwrap()
                .unwrap();
            let env: IpcEnvelope = serde_json::from_str(&line).unwrap();
            assert_eq!(env.command, IpcCommand::SyncPolicy);
            assert_eq!(env.auth_token.as_deref(), Some("custom-boot-token-123"));

            let mut out = serde_json::to_string(&IpcResponse::ok_message("ok", None)).unwrap();
            out.push('\n');
            write_half.write_all(out.as_bytes()).await.unwrap();
            write_half.flush().await.unwrap();
        });

        let client = IpcClient::new(sock_path.to_string_lossy().to_string())
            .with_token_path(token_path);
        let resp = client.send(&IpcCommand::SyncPolicy).await.unwrap();
        assert!(resp.ok);
        server.await.unwrap();
    }
}
