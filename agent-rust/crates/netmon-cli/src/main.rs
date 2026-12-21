use std::net::IpAddr;
use std::path::{Path, PathBuf};
use std::str::FromStr;

use anyhow::{Context, Result};
use chrono::Utc;
use clap::{Parser, Subcommand, ValueEnum};
use netmon_core::{
    default_cli_config_dir, ApiClient, CliCredentials, CliEnrollRequest, OsType,
};
use netmon_daemon::firewall::{
    default_platform_driver, linux_nft::build_nft_script, macos_pf::build_pf_anchor,
    windows_wfp::build_windows_firewall_script, FirewallConfig,
};

const AGENT_VERSION: &str = env!("CARGO_PKG_VERSION");

#[derive(Debug, Parser)]
#[command(
    name = "netmon-cli",
    version,
    about = "Headless server CLI for NetworkMonitor"
)]
struct Cli {
    #[command(subcommand)]
    command: Commands,
}

#[derive(Debug, Clone, Copy, PartialEq, Eq, ValueEnum)]
enum TargetOs {
    Linux,
    Windows,
    Macos,
}

#[derive(Debug, Subcommand)]
enum Commands {
    /// Enroll this server with a Setup Key, save credentials, and fetch live policy
    Up {
        #[arg(long)]
        server: String,

        #[arg(long)]
        setup_key: Option<String>,

        /// Read setup key from a restricted file (avoids exposing secrets in `ps` / shell history)
        #[arg(long)]
        setup_key_file: Option<PathBuf>,

        /// Read setup key from stdin
        #[arg(long)]
        setup_key_stdin: bool,

        #[arg(long)]
        name: Option<String>,

        #[arg(long)]
        lan_ip: Option<String>,

        #[arg(long)]
        netbird_ip: Option<String>,

        /// Explicit DNS server IP override when server returns a hostname
        #[arg(long)]
        dns_ip: Option<IpAddr>,

        /// Protected control-plane/VPN IPs always exempted from blocking
        #[arg(long = "protected-ip")]
        protected_ips: Vec<IpAddr>,

        /// Allow plaintext http:// / ws:// to non-loopback servers (NOT recommended)
        #[arg(long)]
        allow_insecure_http: bool,

        #[arg(long)]
        no_firewall: bool,

        #[arg(long, default_value_os_t = default_cli_config_dir())]
        config_dir: PathBuf,
    },

    /// Show saved credentials, server health, and active policy summary
    Status {
        #[arg(long, default_value_os_t = default_cli_config_dir())]
        config_dir: PathBuf,
    },

    /// Print the live policy from the server (JSON by default)
    Policy {
        #[arg(long, default_value_os_t = default_cli_config_dir())]
        config_dir: PathBuf,

        /// Print a compact human-readable summary instead of JSON
        #[arg(long)]
        summary: bool,
    },

    /// Roll back firewall rules and remove saved credentials
    Down {
        #[arg(long, default_value_os_t = default_cli_config_dir())]
        config_dir: PathBuf,
    },

    /// Preview generated firewall rules for Linux, Windows, or macOS without applying them
    FirewallPreview {
        #[arg(long)]
        dns_ip: IpAddr,

        #[arg(long, default_value_t = 53)]
        dns_port: u16,

        #[arg(long = "protected-ip")]
        protected_ips: Vec<IpAddr>,

        #[arg(long, value_enum, default_value_t = TargetOs::Linux)]
        os: TargetOs,
    },
}

fn detect_hostname() -> String {
    std::env::var("HOSTNAME")
        .or_else(|_| std::env::var("COMPUTERNAME"))
        .ok()
        .filter(|s| !s.trim().is_empty())
        .or_else(|| {
            std::fs::read_to_string("/etc/hostname")
                .ok()
                .map(|s| s.trim().to_string())
                .filter(|s| !s.is_empty())
        })
        .unwrap_or_else(|| "netmon-server".to_string())
}

fn detect_os_version() -> Option<String> {
    #[cfg(target_os = "linux")]
    {
        if let Ok(content) = std::fs::read_to_string("/etc/os-release") {
            for line in content.lines() {
                if let Some(val) = line.strip_prefix("PRETTY_NAME=") {
                    return Some(val.trim_matches('"').to_string());
                }
            }
        }
        None
    }
    #[cfg(not(target_os = "linux"))]
    {
        Some(std::env::consts::OS.to_string())
    }
}

fn render_firewall_preview(
    dns_ip: IpAddr,
    dns_port: u16,
    protected_ips: Vec<IpAddr>,
    os: TargetOs,
) -> String {
    let cfg = FirewallConfig::new(dns_ip, dns_port).with_protected_ips(protected_ips);
    match os {
        TargetOs::Linux => build_nft_script(&cfg),
        TargetOs::Windows => build_windows_firewall_script(&cfg),
        TargetOs::Macos => build_pf_anchor(&cfg),
    }
}

#[tokio::main]
async fn main() -> Result<()> {
    let cli = Cli::parse();
    match cli.command {
        Commands::Up {
            server,
            setup_key,
            setup_key_file,
            setup_key_stdin,
            name,
            lan_ip,
            netbird_ip,
            dns_ip,
            protected_ips,
            allow_insecure_http,
            no_firewall,
            config_dir,
        } => {
            let resolved_key = resolve_setup_key(setup_key, setup_key_file, setup_key_stdin)?;
            cmd_up(
                server,
                resolved_key,
                name,
                lan_ip,
                netbird_ip,
                dns_ip,
                protected_ips,
                allow_insecure_http,
                no_firewall,
                &config_dir,
            )
            .await
        }
        Commands::Status { config_dir } => cmd_status(&config_dir).await,
        Commands::Policy { config_dir, summary } => cmd_policy(&config_dir, summary).await,
        Commands::Down { config_dir } => cmd_down(&config_dir),
        Commands::FirewallPreview {
            dns_ip,
            dns_port,
            protected_ips,
            os,
        } => {
            print!("{}", render_firewall_preview(dns_ip, dns_port, protected_ips, os));
            Ok(())
        }
    }
}

fn resolve_setup_key(
    setup_key: Option<String>,
    setup_key_file: Option<PathBuf>,
    setup_key_stdin: bool,
) -> Result<String> {
    if let Some(k) = setup_key {
        let trimmed = k.trim().to_string();
        if !trimmed.is_empty() {
            eprintln!("Warning: --setup-key exposes the key in process listings; prefer --setup-key-file, --setup-key-stdin, or NETMON_SETUP_KEY.");
            return Ok(trimmed);
        }
    }
    if let Some(path) = setup_key_file {
        let raw = std::fs::read_to_string(&path)
            .with_context(|| format!("failed to read setup key from {}", path.display()))?;
        let trimmed = raw.trim().to_string();
        if !trimmed.is_empty() {
            return Ok(trimmed);
        }
    }
    if setup_key_stdin {
        use std::io::Read;
        let mut buf = String::new();
        std::io::stdin().read_to_string(&mut buf)?;
        let trimmed = buf.trim().to_string();
        if !trimmed.is_empty() {
            return Ok(trimmed);
        }
    }
    if let Ok(env_key) = std::env::var("NETMON_SETUP_KEY") {
        let trimmed = env_key.trim().to_string();
        if !trimmed.is_empty() {
            return Ok(trimmed);
        }
    }
    anyhow::bail!(
        "No setup key provided. Supply --setup-key-file, --setup-key-stdin, NETMON_SETUP_KEY, or --setup-key."
    )
}

#[allow(clippy::too_many_arguments)]
async fn cmd_up(
    server: String,
    setup_key: String,
    name: Option<String>,
    lan_ip: Option<String>,
    netbird_ip: Option<String>,
    dns_ip_override: Option<IpAddr>,
    protected_ips: Vec<IpAddr>,
    allow_insecure_http: bool,
    no_firewall: bool,
    config_dir: &Path,
) -> Result<()> {
    let api = ApiClient::new_with_options(&server, allow_insecure_http)?;
    let hostname = detect_hostname();
    let req = CliEnrollRequest {
        setup_key,
        hostname,
        display_name: name,
        lan_ip,
        net_bird_ip: netbird_ip,
        os_type: OsType::current(),
        os_version: detect_os_version(),
        agent_version: Some(AGENT_VERSION.to_string()),
    };

    let enrolled = api
        .cli_enroll(&req)
        .await
        .context("failed to enroll device with server")?;

    let policy = api
        .cli_policy(&enrolled.device_token)
        .await
        .context("enrolled device, but failed to fetch initial policy")?;

    let mut firewall_applied = false;
    if no_firewall {
        println!("Firewall: skipped (--no-firewall)");
    } else if policy.enforcement_enabled {
        let dns_ip = match dns_ip_override {
            Some(ip) => ip,
            None => IpAddr::from_str(enrolled.dns_server.trim()).with_context(|| {
                format!(
                    "server returned non-IP dnsServer '{}'; re-run with --dns-ip <IP> or --no-firewall",
                    enrolled.dns_server
                )
            })?,
        };
        let driver = default_platform_driver();
        let cfg = FirewallConfig::new(dns_ip, policy.dns_port).with_protected_ips(protected_ips);
        driver
            .apply(&cfg)
            .with_context(|| format!("failed to apply {} firewall rules", driver.backend_name()))?;
        firewall_applied = true;
        println!("Firewall: active ({})", driver.backend_name());
    } else {
        println!("Firewall: not applied (enforcementEnabled=false on server)");
    }

    let creds = CliCredentials {
        server_url: api.base_url().to_string(),
        device_id: enrolled.device_id,
        device_token: enrolled.device_token.clone(),
        device_name: enrolled.name.clone(),
        dns_server: dns_ip_override
            .map(|ip| ip.to_string())
            .unwrap_or_else(|| enrolled.dns_server.clone()),
        dns_port: policy.dns_port,
        override_mode: enrolled.override_mode.clone(),
        firewall_enabled: firewall_applied,
        applied_presets: enrolled.applied_presets.clone(),
        enrolled_at_utc: Some(Utc::now()),
    };

    let saved_path = creds.save(config_dir)?;
    println!("Enrolled device: {} ({})", enrolled.name, enrolled.device_id);
    println!("Credentials saved: {} (mode 0600 on Unix)", saved_path.display());
    println!("Server: {}", api.base_url());
    println!("DNS target: {}:{}", creds.dns_server, policy.dns_port);
    println!(
        "Policy: masterMode={}, overrideMode={}, enforcementEnabled={}, activeRules={}",
        policy.master_mode,
        policy.override_mode,
        policy.enforcement_enabled,
        policy.active_rules.len()
    );
    if !enrolled.applied_presets.is_empty() {
        println!("Applied presets: {}", enrolled.applied_presets.join(", "));
    }

    Ok(())
}

async fn cmd_status(config_dir: &Path) -> Result<()> {
    let creds = match CliCredentials::load(config_dir) {
        Ok(c) => c,
        Err(_) => {
            println!("Status: not enrolled");
            println!("Config dir: {}", config_dir.display());
            return Ok(());
        }
    };

    println!("Status: enrolled");
    println!("Device: {} ({})", creds.device_name, creds.device_id);
    println!("Server: {}", creds.server_url);
    println!("DNS target: {}:{}", creds.dns_server, creds.dns_port);
    println!("Stored overrideMode: {}", creds.override_mode);
    println!("Firewall enabled in config: {}", creds.firewall_enabled);
    if !creds.applied_presets.is_empty() {
        println!("Applied presets: {}", creds.applied_presets.join(", "));
    }

    let api = ApiClient::new(&creds.server_url)?;
    match api.health().await {
        Ok(h) => {
            println!(
                "Server health: {} (masterMode={}, dnsEnabled={}, dnsPort={})",
                h.status, h.master_mode, h.dns_enabled, h.dns_port
            );
        }
        Err(e) => {
            println!("Server health: unreachable ({e})");
        }
    }

    match api.cli_policy(&creds.device_token).await {
        Ok(p) => {
            println!(
                "Live policy: masterMode={}, overrideMode={}, enforcementEnabled={}, activeRules={}",
                p.master_mode,
                p.override_mode,
                p.enforcement_enabled,
                p.active_rules.len()
            );
        }
        Err(e) => {
            println!("Live policy: unavailable ({e})");
        }
    }

    Ok(())
}

async fn cmd_policy(config_dir: &Path, summary: bool) -> Result<()> {
    let creds = CliCredentials::load(config_dir)?;
    let api = ApiClient::new(&creds.server_url)?;
    let policy = api.cli_policy(&creds.device_token).await?;

    if summary {
        println!("Device ID: {}", policy.device_id);
        println!("Master mode: {}", policy.master_mode);
        println!("Override mode: {}", policy.override_mode);
        println!("Enforcement enabled: {}", policy.enforcement_enabled);
        println!("DNS port: {}", policy.dns_port);
        if let Some(until) = policy.maintenance_bypass_until_utc {
            println!("Maintenance bypass until: {}", until.to_rfc3339());
        }
        println!("Protected domains: {}", policy.protected_domains.len());
        println!("Blocked DoH hostnames: {}", policy.blocked_doh_hostnames.len());
        println!("Active rules ({}):", policy.active_rules.len());
        for rule in &policy.active_rules {
            println!(
                "  - [{} / {} / {}] {}",
                rule.action, rule.scope, rule.match_type, rule.pattern
            );
        }
    } else {
        println!("{}", serde_json::to_string_pretty(&policy)?);
    }

    Ok(())
}

fn cmd_down(config_dir: &Path) -> Result<()> {
    let driver = default_platform_driver();
    match driver.rollback() {
        Ok(()) => println!("Firewall: rolled back ({})", driver.backend_name()),
        Err(e) => eprintln!("Warning: firewall rollback error: {e}"),
    }

    let removed = CliCredentials::remove(config_dir)?;
    if removed {
        println!(
            "Credentials removed: {}",
            CliCredentials::credentials_path(config_dir).display()
        );
    } else {
        println!(
            "No credentials file found at {}",
            CliCredentials::credentials_path(config_dir).display()
        );
    }
    Ok(())
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn parses_up_subcommand_flags() {
        let cli = Cli::try_parse_from([
            "netmon-cli",
            "up",
            "--server",
            "http://192.0.2.10:8080",
            "--setup-key",
            "nm_sk_123",
            "--name",
            "Media Server",
            "--lan-ip",
            "192.0.2.50",
            "--netbird-ip",
            "100.64.0.50",
            "--no-firewall",
            "--config-dir",
            "/tmp/nm-test",
        ])
        .unwrap();

        match cli.command {
            Commands::Up {
                server,
                setup_key,
                name,
                lan_ip,
                netbird_ip,
                no_firewall,
                config_dir,
                ..
            } => {
                assert_eq!(server, "http://192.0.2.10:8080");
                assert_eq!(setup_key.as_deref(), Some("nm_sk_123"));
                assert_eq!(name.as_deref(), Some("Media Server"));
                assert_eq!(lan_ip.as_deref(), Some("192.0.2.50"));
                assert_eq!(netbird_ip.as_deref(), Some("100.64.0.50"));
                assert!(no_firewall);
                assert_eq!(config_dir, PathBuf::from("/tmp/nm-test"));
            }
            _ => panic!("expected Up command"),
        }
    }

    #[test]
    fn parses_status_policy_down_and_preview() {
        assert!(matches!(
            Cli::try_parse_from(["netmon-cli", "status", "--config-dir", "/tmp/c"])
                .unwrap()
                .command,
            Commands::Status { .. }
        ));
        assert!(matches!(
            Cli::try_parse_from(["netmon-cli", "policy", "--summary"])
                .unwrap()
                .command,
            Commands::Policy { summary: true, .. }
        ));
        assert!(matches!(
            Cli::try_parse_from(["netmon-cli", "down"])
                .unwrap()
                .command,
            Commands::Down { .. }
        ));

        let preview = Cli::try_parse_from([
            "netmon-cli",
            "firewall-preview",
            "--dns-ip",
            "192.0.2.10",
            "--os",
            "macos",
        ])
        .unwrap();
        match preview.command {
            Commands::FirewallPreview {
                dns_ip,
                dns_port,
                os,
                ..
            } => {
                assert_eq!(dns_ip.to_string(), "192.0.2.10");
                assert_eq!(dns_port, 53);
                assert_eq!(os, TargetOs::Macos);
            }
            _ => panic!("expected FirewallPreview command"),
        }
    }

    #[test]
    fn supports_version_and_help_flags() {
        use clap::error::ErrorKind;

        let ver_err = Cli::try_parse_from(["netmon-cli", "--version"]).unwrap_err();
        assert_eq!(ver_err.kind(), ErrorKind::DisplayVersion);

        let short_ver_err = Cli::try_parse_from(["netmon-cli", "-V"]).unwrap_err();
        assert_eq!(short_ver_err.kind(), ErrorKind::DisplayVersion);

        let help_err = Cli::try_parse_from(["netmon-cli", "--help"]).unwrap_err();
        assert_eq!(help_err.kind(), ErrorKind::DisplayHelp);
    }

    #[test]
    fn firewall_preview_renders_all_three_platforms() {
        let ip = IpAddr::from_str("192.0.2.10").unwrap();
        let linux = render_firewall_preview(ip, 53, vec![], TargetOs::Linux);
        let windows = render_firewall_preview(ip, 53, vec![], TargetOs::Windows);
        let macos = render_firewall_preview(ip, 53, vec![], TargetOs::Macos);

        assert!(linux.contains("table inet netmon"));
        assert!(windows.contains("NetworkMonitor-Allow-DNS-UDP"));
        assert!(macos.contains("/etc/pf.anchors/com.networkmonitor"));
    }
}
