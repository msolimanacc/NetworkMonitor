use anyhow::{Context, Result};
use chrono::{DateTime, Utc};
use serde::{Deserialize, Serialize};
use tokio::io::{AsyncBufReadExt, AsyncWriteExt, BufReader};
use uuid::Uuid;

#[cfg(unix)]
pub const DEFAULT_IPC_PATH: &str = "/run/netmon/daemon.sock";
#[cfg(windows)]
pub const DEFAULT_IPC_PATH: &str = "127.0.0.1:47621";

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
}

impl IpcClient {
    pub fn new(endpoint: impl Into<String>) -> Self {
        Self {
            endpoint: endpoint.into(),
        }
    }

    pub fn default_client() -> Self {
        Self::new(DEFAULT_IPC_PATH)
    }

    pub fn endpoint(&self) -> &str {
        &self.endpoint
    }

    pub async fn send(&self, cmd: &IpcCommand) -> Result<IpcResponse> {
        let mut line = serde_json::to_string(cmd).context("failed to serialize IPC command")?;
        line.push('\n');

        #[cfg(unix)]
        let response_line = {
            let stream = tokio::net::UnixStream::connect(&self.endpoint)
                .await
                .with_context(|| format!("failed to connect to daemon socket {}", self.endpoint))?;
            round_trip_stream(stream, &line).await?
        };

        #[cfg(windows)]
        let response_line = {
            let stream = tokio::net::TcpStream::connect(&self.endpoint)
                .await
                .with_context(|| format!("failed to connect to daemon IPC {}", self.endpoint))?;
            round_trip_stream(stream, &line).await?
        };

        serde_json::from_str(&response_line).context("failed to parse daemon IPC response")
    }
}

pub async fn round_trip_stream<S>(stream: S, payload: &str) -> Result<String>
where
    S: tokio::io::AsyncRead + tokio::io::AsyncWrite + Unpin,
{
    let (read_half, mut write_half) = tokio::io::split(stream);
    write_half
        .write_all(payload.as_bytes())
        .await
        .context("failed to write IPC request")?;
    write_half.flush().await.context("failed to flush IPC request")?;

    let mut reader = BufReader::new(read_half);
    let mut line = String::new();
    let bytes = reader
        .read_line(&mut line)
        .await
        .context("failed to read IPC response")?;
    if bytes == 0 {
        anyhow::bail!("daemon closed IPC connection without responding");
    }
    Ok(line)
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn ipc_command_json_lines_roundtrip() {
        let cmd = IpcCommand::SetEnforcement { enabled: false };
        let json = serde_json::to_string(&cmd).unwrap();
        assert!(json.contains("\"command\":\"setEnforcement\""));
        let decoded: IpcCommand = serde_json::from_str(&json).unwrap();
        assert_eq!(decoded, cmd);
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
            let mut reader = BufReader::new(read_half);
            let mut line = String::new();
            reader.read_line(&mut line).await.unwrap();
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
}
