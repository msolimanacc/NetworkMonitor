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

#[derive(Debug, Clone, Serialize, Deserialize, PartialEq, Eq)]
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

impl CliCredentials {
    pub fn credentials_path(config_dir: &Path) -> PathBuf {
        config_dir.join(CREDENTIALS_FILE_NAME)
    }

    pub fn load(config_dir: &Path) -> Result<Self> {
        load_json(&Self::credentials_path(config_dir))
    }

    pub fn save(&self, config_dir: &Path) -> Result<PathBuf> {
        let path = Self::credentials_path(config_dir);
        save_secret_json(&path, self)?;
        Ok(path)
    }

    pub fn remove(config_dir: &Path) -> Result<bool> {
        remove_file_if_exists(&Self::credentials_path(config_dir))
    }
}

#[derive(Debug, Clone, Serialize, Deserialize, PartialEq, Eq)]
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

impl ClientCredentials {
    pub fn credentials_path(config_dir: &Path) -> PathBuf {
        config_dir.join(CLIENT_CREDENTIALS_FILE_NAME)
    }

    pub fn load(config_dir: &Path) -> Result<Self> {
        load_json(&Self::credentials_path(config_dir))
    }

    pub fn save(&self, config_dir: &Path) -> Result<PathBuf> {
        let path = Self::credentials_path(config_dir);
        save_secret_json(&path, self)?;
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

pub fn default_client_config_dir() -> PathBuf {
    #[cfg(target_os = "windows")]
    {
        if let Ok(appdata) = std::env::var("APPDATA") {
            return PathBuf::from(appdata).join("NetworkMonitor");
        }
        default_cli_config_dir()
    }
    #[cfg(target_os = "macos")]
    {
        if let Ok(home) = std::env::var("HOME") {
            return PathBuf::from(home)
                .join("Library")
                .join("Application Support")
                .join("NetworkMonitor");
        }
        PathBuf::from("/tmp/netmon-client")
    }
    #[cfg(not(any(target_os = "windows", target_os = "macos")))]
    {
        if let Ok(xdg) = std::env::var("XDG_CONFIG_HOME") {
            return PathBuf::from(xdg).join("networkmonitor");
        }
        if let Ok(home) = std::env::var("HOME") {
            return PathBuf::from(home).join(".config").join("networkmonitor");
        }
        PathBuf::from("/tmp/netmon-client")
    }
}

fn load_json<T: DeserializeOwned>(path: &Path) -> Result<T> {
    let raw = fs::read_to_string(path)
        .with_context(|| format!("failed to read credentials from {}", path.display()))?;
    let parsed = serde_json::from_str(&raw)
        .with_context(|| format!("failed to parse JSON from {}", path.display()))?;
    Ok(parsed)
}

pub fn save_secret_json<T: Serialize>(path: &Path, value: &T) -> Result<()> {
    let parent = path
        .parent()
        .ok_or_else(|| anyhow::anyhow!("credentials path has no parent: {}", path.display()))?;
    fs::create_dir_all(parent)
        .with_context(|| format!("failed to create config dir {}", parent.display()))?;

    let payload = serde_json::to_vec_pretty(value).context("failed to serialize credentials")?;

    let tmp_path = path.with_extension("json.tmp");
    let mut file = create_restricted_file(&tmp_path)?;
    file.write_all(&payload)
        .with_context(|| format!("failed to write temp credentials {}", tmp_path.display()))?;
    file.write_all(b"\n")
        .with_context(|| format!("failed to write trailing newline {}", tmp_path.display()))?;
    file.sync_all()
        .with_context(|| format!("failed to sync temp credentials {}", tmp_path.display()))?;
    drop(file);

    fs::rename(&tmp_path, path)
        .with_context(|| format!("failed to commit credentials to {}", path.display()))?;
    enforce_secret_permissions(path)?;
    Ok(())
}

fn create_restricted_file(path: &Path) -> Result<fs::File> {
    #[cfg(unix)]
    {
        use std::os::unix::fs::OpenOptionsExt;
        fs::OpenOptions::new()
            .create(true)
            .write(true)
            .truncate(true)
            .mode(0o600)
            .open(path)
            .with_context(|| format!("failed to create {}", path.display()))
    }
    #[cfg(not(unix))]
    {
        fs::OpenOptions::new()
            .create(true)
            .write(true)
            .truncate(true)
            .open(path)
            .with_context(|| format!("failed to create {}", path.display()))
    }
}

fn enforce_secret_permissions(path: &Path) -> Result<()> {
    #[cfg(unix)]
    {
        use std::os::unix::fs::PermissionsExt;
        let perms = fs::Permissions::from_mode(0o600);
        fs::set_permissions(path, perms)
            .with_context(|| format!("failed to set 0600 permissions on {}", path.display()))?;
    }
    #[cfg(not(unix))]
    {
        let _ = path;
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
            server_url: "http://192.0.2.10:8080".to_string(),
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

        let path = creds.save(dir.path()).unwrap();
        assert!(path.exists());

        #[cfg(unix)]
        {
            use std::os::unix::fs::PermissionsExt;
            let mode = fs::metadata(&path).unwrap().permissions().mode() & 0o777;
            assert_eq!(mode, 0o600, "credentials.json must have 0600 permissions");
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
