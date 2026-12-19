use std::fmt;
use std::fs;
use std::io::Write;
use std::path::{Path, PathBuf};

use anyhow::{Context, Result};
use chrono::{DateTime, Utc};
use serde::{de::DeserializeOwned, Deserialize, Serialize};
use uuid::Uuid;

pub const DEFAULT_CLI_CONFIG_DIR: &str = "/etc/netmon";
pub const CREDENTIALS_FILE_NAME: &str = "credentials.json";
pub const CLIENT_CREDENTIALS_FILE_NAME: &str = "client.json";

#[derive(Clone, Serialize, Deserialize, PartialEq, Eq)]
#[serde(rename_all = "camelCase")]
pub struct CliCredentials {
    pub server_url: String,
    pub device_id: Uuid,
    pub device_token: String,
    pub device_name: String,
    pub dns_server: String,
    pub dns_port: u16,
    #[serde(default)]
    pub override_mode: String,
    #[serde(default)]
    pub firewall_enabled: bool,
    #[serde(default)]
    pub applied_presets: Vec<String>,
    #[serde(default)]
    pub enrolled_at_utc: Option<DateTime<Utc>>,
}

impl fmt::Debug for CliCredentials {
    fn fmt(&self, f: &mut fmt::Formatter<'_>) -> fmt::Result {
        f.debug_struct("CliCredentials")
            .field("server_url", &self.server_url)
            .field("device_id", &self.device_id)
            .field("device_token", &"[REDACTED]")
            .field("device_name", &self.device_name)
            .field("dns_server", &self.dns_server)
            .field("dns_port", &self.dns_port)
            .field("override_mode", &self.override_mode)
            .field("firewall_enabled", &self.firewall_enabled)
            .field("applied_presets", &self.applied_presets)
            .field("enrolled_at_utc", &self.enrolled_at_utc)
            .finish()
    }
}

impl CliCredentials {
    pub fn credentials_path(config_dir: &Path) -> PathBuf {
        config_dir.join(CREDENTIALS_FILE_NAME)
    }

    pub fn load(config_dir: &Path) -> Result<Self> {
        load_json(&Self::credentials_path(config_dir))
    }

    pub fn save(&self, config_dir: &Path) -> Result<PathBuf> {
        let path = Self::credentials_path(config_dir);
        save_secret_json_with_scope(&path, self, SecretScope::MachineAdminOnly)?;
        Ok(path)
    }

    pub fn remove(config_dir: &Path) -> Result<bool> {
        remove_file_if_exists(&Self::credentials_path(config_dir))
    }
}

#[derive(Clone, Serialize, Deserialize, PartialEq, Eq)]
#[serde(rename_all = "camelCase")]
pub struct ClientCredentials {
    pub server_url: String,
    pub access_token: String,
    pub refresh_token: String,
    pub user_id: Uuid,
    pub username: String,
    pub role: String,
    pub can_self_approve: bool,
    #[serde(default)]
    pub device_id: Option<Uuid>,
    #[serde(default)]
    pub saved_at_utc: Option<DateTime<Utc>>,
}

impl fmt::Debug for ClientCredentials {
    fn fmt(&self, f: &mut fmt::Formatter<'_>) -> fmt::Result {
        f.debug_struct("ClientCredentials")
            .field("server_url", &self.server_url)
            .field("access_token", &"[REDACTED]")
            .field("refresh_token", &"[REDACTED]")
            .field("user_id", &self.user_id)
            .field("username", &self.username)
            .field("role", &self.role)
            .field("can_self_approve", &self.can_self_approve)
            .field("device_id", &self.device_id)
            .field("saved_at_utc", &self.saved_at_utc)
            .finish()
    }
}

impl ClientCredentials {
    pub fn credentials_path(config_dir: &Path) -> PathBuf {
        config_dir.join(CLIENT_CREDENTIALS_FILE_NAME)
    }

    pub fn load(config_dir: &Path) -> Result<Self> {
        load_json(&Self::credentials_path(config_dir))
    }

    pub fn save(&self, config_dir: &Path) -> Result<PathBuf> {
        let path = Self::credentials_path(config_dir);
        save_secret_json_with_scope(&path, self, SecretScope::CurrentUserOnly)?;
        Ok(path)
    }

    pub fn remove(config_dir: &Path) -> Result<bool> {
        remove_file_if_exists(&Self::credentials_path(config_dir))
    }
}

pub fn default_cli_config_dir() -> PathBuf {
    #[cfg(target_os = "windows")]
    {
        if let Ok(program_data) = std::env::var("PROGRAMDATA") {
            return PathBuf::from(program_data).join("NetworkMonitor");
        }
        PathBuf::from(r"C:\ProgramData\NetworkMonitor")
    }
    #[cfg(not(target_os = "windows"))]
    {
        PathBuf::from(DEFAULT_CLI_CONFIG_DIR)
    }
}

pub fn try_default_client_config_dir() -> Result<PathBuf> {
    #[cfg(target_os = "windows")]
    {
        if let Ok(appdata) = std::env::var("APPDATA") {
            if !appdata.trim().is_empty() {
                return Ok(PathBuf::from(appdata).join("NetworkMonitor"));
            }
        }
        anyhow::bail!("APPDATA environment variable is not set; cannot determine client config directory")
    }
    #[cfg(target_os = "macos")]
    {
        if let Ok(home) = std::env::var("HOME") {
            if !home.trim().is_empty() {
                return Ok(PathBuf::from(home)
                    .join("Library")
                    .join("Application Support")
                    .join("NetworkMonitor"));
            }
        }
        anyhow::bail!("HOME environment variable is not set; cannot determine client config directory")
    }
    #[cfg(not(any(target_os = "windows", target_os = "macos")))]
    {
        if let Ok(xdg) = std::env::var("XDG_CONFIG_HOME") {
            if !xdg.trim().is_empty() {
                return Ok(PathBuf::from(xdg).join("networkmonitor"));
            }
        }
        if let Ok(home) = std::env::var("HOME") {
            if !home.trim().is_empty() {
                return Ok(PathBuf::from(home).join(".config").join("networkmonitor"));
            }
        }
        anyhow::bail!("Neither XDG_CONFIG_HOME nor HOME is set; cannot determine client config directory")
    }
}

pub fn default_client_config_dir() -> PathBuf {
    try_default_client_config_dir().unwrap_or_else(|_| PathBuf::from(".networkmonitor-config"))
}

fn load_json<T: DeserializeOwned>(path: &Path) -> Result<T> {
    let raw = fs::read_to_string(path)
        .with_context(|| format!("failed to read credentials from {}", path.display()))?;
    let parsed = serde_json::from_str(&raw)
        .with_context(|| format!("failed to parse JSON from {}", path.display()))?;
    Ok(parsed)
}

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum SecretScope {
    /// Machine-level daemon secrets (`credentials.json`, `ipc.token`):
    /// Unix `0600`, Windows SYSTEM + Administrators only.
    MachineAdminOnly,
    /// Per-user desktop client credentials (`client.json`):
    /// Unix `0600`, Windows current user + SYSTEM + Administrators.
    CurrentUserOnly,
}

pub fn save_secret_json<T: Serialize>(path: &Path, value: &T) -> Result<()> {
    save_secret_json_with_scope(path, value, SecretScope::MachineAdminOnly)
}

pub fn save_secret_json_with_scope<T: Serialize>(
    path: &Path,
    value: &T,
    scope: SecretScope,
) -> Result<()> {
    let mut payload = serde_json::to_vec_pretty(value).context("failed to serialize credentials")?;
    payload.push(b'\n');
    save_secret_bytes_with_scope(path, &payload, scope)
}

pub fn save_secret_bytes(path: &Path, payload: &[u8]) -> Result<()> {
    save_secret_bytes_with_scope(path, payload, SecretScope::MachineAdminOnly)
}

pub fn save_secret_bytes_with_scope(
    path: &Path,
    payload: &[u8],
    scope: SecretScope,
) -> Result<()> {
    let parent = path
        .parent()
        .ok_or_else(|| anyhow::anyhow!("secret path has no parent: {}", path.display()))?;
    fs::create_dir_all(parent)
        .with_context(|| format!("failed to create config dir {}", parent.display()))?;
    enforce_dir_permissions(parent)?;

    // Randomized temp filename with create_new(true) (O_CREAT | O_EXCL, mode 0600 on Unix)
    let tmp_name = format!(
        ".{}.{}.tmp",
        path.file_name()
            .and_then(|n| n.to_str())
            .unwrap_or("secret"),
        Uuid::new_v4().simple()
    );
    let tmp_path = parent.join(tmp_name);
    let write_res = (|| -> Result<()> {
        let mut file = create_restricted_file(&tmp_path)?;
        // On Windows, restrict ACL on the empty temp file BEFORE writing secret bytes
        #[cfg(windows)]
        enforce_secret_permissions(&tmp_path, scope)?;

        file.write_all(payload)
            .with_context(|| format!("failed to write temp secret {}", tmp_path.display()))?;
        file.sync_all()
            .with_context(|| format!("failed to sync temp secret {}", tmp_path.display()))?;
        drop(file);

        // Enforce restrictive mode on Unix BEFORE atomic rename
        #[cfg(not(windows))]
        enforce_secret_permissions(&tmp_path, scope)?;

        fs::rename(&tmp_path, path)
            .with_context(|| format!("failed to commit secret to {}", path.display()))?;
        Ok(())
    })();

    if write_res.is_err() {
        let _ = fs::remove_file(&tmp_path);
        return write_res;
    }

    Ok(())
}

fn create_restricted_file(path: &Path) -> Result<fs::File> {
    #[cfg(unix)]
    {
        use std::os::unix::fs::OpenOptionsExt;
        fs::OpenOptions::new()
            .create_new(true)
            .write(true)
            .mode(0o600)
            .open(path)
            .with_context(|| format!("failed to create {}", path.display()))
    }
    #[cfg(not(unix))]
    {
        fs::OpenOptions::new()
            .create_new(true)
            .write(true)
            .open(path)
            .with_context(|| format!("failed to create {}", path.display()))
    }
}

fn enforce_dir_permissions(dir: &Path) -> Result<()> {
    #[cfg(unix)]
    {
        use std::os::unix::fs::PermissionsExt;
        let perms = fs::Permissions::from_mode(0o700);
        if let Err(e) = fs::set_permissions(dir, perms) {
            tracing::warn!(path = %dir.display(), error = %e, "Failed to tighten config dir permissions to 0700");
        }
    }
    #[cfg(not(unix))]
    {
        let _ = dir;
    }
    Ok(())
}

fn enforce_secret_permissions(path: &Path, scope: SecretScope) -> Result<()> {
    #[cfg(unix)]
    {
        let _ = scope;
        use std::os::unix::fs::PermissionsExt;
        let perms = fs::Permissions::from_mode(0o600);
        fs::set_permissions(path, perms)
            .with_context(|| format!("failed to set 0600 permissions on {}", path.display()))?;
    }
    #[cfg(windows)]
    {
        let path_str = path.to_string_lossy();
        let mut args = vec![
            path_str.as_ref().to_string(),
            "/inheritance:r".to_string(),
            "/grant:r".to_string(),
            "*S-1-5-18:(F)".to_string(),
            "*S-1-5-32-544:(F)".to_string(),
        ];
        if scope == SecretScope::CurrentUserOnly {
            let username = std::env::var("USERNAME")
                .ok()
                .filter(|u| !u.trim().is_empty())
                .ok_or_else(|| {
                    anyhow::anyhow!(
                        "USERNAME environment variable is missing; cannot restrict ACL on {}",
                        path.display()
                    )
                })?;
            let principal = match std::env::var("USERDOMAIN") {
                Ok(domain) if !domain.trim().is_empty() => format!("{domain}\\{username}"),
                _ => username,
            };
            args.push(format!("{principal}:(F)"));
        }

        let output = std::process::Command::new("icacls.exe")
            .args(&args)
            .output()
            .with_context(|| format!("failed to execute icacls.exe for {}", path.display()))?;
        if !output.status.success() {
            let stderr = String::from_utf8_lossy(&output.stderr).trim().to_string();
            anyhow::bail!(
                "icacls.exe failed to tighten ACL on {} (exit {:?}): {stderr}",
                path.display(),
                output.status.code()
            );
        }
    }
    #[cfg(not(any(unix, windows)))]
    {
        let _ = (path, scope);
    }
    Ok(())
}

fn remove_file_if_exists(path: &Path) -> Result<bool> {
    match fs::remove_file(path) {
        Ok(()) => Ok(true),
        Err(e) if e.kind() == std::io::ErrorKind::NotFound => Ok(false),
        Err(e) => Err(e).with_context(|| format!("failed to remove {}", path.display())),
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn cli_credentials_roundtrip_and_unix_mode_0600() {
        let dir = tempfile::tempdir().unwrap();
        let creds = CliCredentials {
            server_url: "https://192.0.2.10".to_string(),
            device_id: Uuid::new_v4(),
            device_token: "nm_dt_secret_token".to_string(),
            device_name: "media-server-01".to_string(),
            dns_server: "192.0.2.10".to_string(),
            dns_port: 53,
            override_mode: "Strict".to_string(),
            firewall_enabled: true,
            applied_presets: vec!["debian-ubuntu-apt".to_string()],
            enrolled_at_utc: Some(Utc::now()),
        };

        let dbg = format!("{creds:?}");
        assert!(!dbg.contains("nm_dt_secret_token"));
        assert!(dbg.contains("[REDACTED]"));

        let path = creds.save(dir.path()).unwrap();
        assert!(path.exists());

        #[cfg(unix)]
        {
            use std::os::unix::fs::PermissionsExt;
            let mode = fs::metadata(&path).unwrap().permissions().mode() & 0o777;
            assert_eq!(mode, 0o600, "credentials.json must have 0600 permissions");
            let dir_mode = fs::metadata(dir.path()).unwrap().permissions().mode() & 0o777;
            assert_eq!(dir_mode, 0o700, "config dir must have 0700 permissions");
        }

        let loaded = CliCredentials::load(dir.path()).unwrap();
        assert_eq!(loaded, creds);
        assert!(CliCredentials::remove(dir.path()).unwrap());
        assert!(!CliCredentials::remove(dir.path()).unwrap());
    }

    #[test]
    fn client_credentials_roundtrip() {
        let dir = tempfile::tempdir().unwrap();
        let creds = ClientCredentials {
            server_url: "https://netmon.local".to_string(),
            access_token: "jwt-1".to_string(),
            refresh_token: "rt-1".to_string(),
            user_id: Uuid::new_v4(),
            username: "alice".to_string(),
            role: "User".to_string(),
            can_self_approve: true,
            device_id: None,
            saved_at_utc: Some(Utc::now()),
        };

        let dbg = format!("{creds:?}");
        assert!(!dbg.contains("jwt-1"));
        assert!(!dbg.contains("rt-1"));

        let path = creds.save(dir.path()).unwrap();
        #[cfg(unix)]
        {
            use std::os::unix::fs::PermissionsExt;
            let mode = fs::metadata(&path).unwrap().permissions().mode() & 0o777;
            assert_eq!(mode, 0o600);
        }
        let loaded = ClientCredentials::load(dir.path()).unwrap();
        assert_eq!(loaded, creds);
    }
}
