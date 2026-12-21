use std::net::IpAddr;
use std::path::PathBuf;
use std::sync::Arc;

use anyhow::Result;
use clap::Parser;
use netmon_core::{default_cli_config_dir, ApiClient, CliCredentials, DEFAULT_IPC_PATH};
use netmon_daemon::firewall::{default_platform_driver, FirewallDriver, MockFirewallDriver};
use netmon_daemon::DaemonService;
use tracing::info;
use tracing_subscriber::EnvFilter;

#[derive(Debug, Parser)]
#[command(name = "netmon-daemon", version, about = "NetworkMonitor DNS Lock & Firewall Daemon")]
struct Args {
    /// Directory containing credentials.json
    #[arg(long, default_value_os_t = default_cli_config_dir())]
    config_dir: PathBuf,

    /// Local IPC endpoint (Unix socket path on Unix, named pipe on Windows)
    #[arg(long, default_value = DEFAULT_IPC_PATH)]
    socket: String,

    /// Explicit DNS server IP (overrides dnsServer in credentials.json when hostname is used)
    #[arg(long)]
    dns_ip: Option<IpAddr>,

    /// Protected control-plane/VPN IPs always exempted from blocking
    #[arg(long = "protected-ip")]
    protected_ips: Vec<IpAddr>,

    /// Allow plaintext http:// / ws:// to non-loopback server URLs (NOT recommended)
    #[arg(long)]
    allow_insecure_http: bool,

    /// Use mock in-memory firewall driver (no kernel modifications)
    #[arg(long)]
    mock_firewall: bool,
}

#[tokio::main]
async fn main() -> Result<()> {
    tracing_subscriber::fmt()
        .with_env_filter(
            EnvFilter::try_from_default_env().unwrap_or_else(|_| EnvFilter::new("info")),
        )
        .init();

    let args = Args::parse();
    let creds = CliCredentials::load(&args.config_dir)?;
    let api = ApiClient::new_with_options(&creds.server_url, args.allow_insecure_http)?;

    let driver: Arc<dyn FirewallDriver> = if args.mock_firewall {
        Arc::new(MockFirewallDriver::new())
    } else {
        Arc::from(default_platform_driver())
    };

    info!(
        device_id = %creds.device_id,
        server = %creds.server_url,
        backend = driver.backend_name(),
        "Starting netmon-daemon"
    );

    let svc = Arc::new(DaemonService::new(
        api,
        driver,
        args.config_dir,
        creds,
        args.dns_ip,
        args.protected_ips,
    ));

    let shutdown_svc = Arc::clone(&svc);
    tokio::spawn(async move {
        #[cfg(unix)]
        {
            use tokio::signal::unix::{signal, SignalKind};
            let mut sigterm = signal(SignalKind::terminate()).expect("failed to install SIGTERM handler");
            tokio::select! {
                _ = tokio::signal::ctrl_c() => info!("Received SIGINT; shutting down daemon"),
                _ = sigterm.recv() => info!("Received SIGTERM; shutting down daemon"),
            }
        }
        #[cfg(not(unix))]
        {
            if tokio::signal::ctrl_c().await.is_ok() {
                info!("Received SIGINT; shutting down daemon");
            }
        }
        shutdown_svc.request_shutdown();
    });

    svc.run(args.socket).await
}

#[cfg(test)]
mod tests {
    use super::*;
    use clap::error::ErrorKind;

    #[test]
    fn supports_version_and_help_flags() {
        let ver_err = Args::try_parse_from(["netmon-daemon", "--version"]).unwrap_err();
        assert_eq!(ver_err.kind(), ErrorKind::DisplayVersion);

        let short_ver_err = Args::try_parse_from(["netmon-daemon", "-V"]).unwrap_err();
        assert_eq!(short_ver_err.kind(), ErrorKind::DisplayVersion);

        let help_err = Args::try_parse_from(["netmon-daemon", "--help"]).unwrap_err();
        assert_eq!(help_err.kind(), ErrorKind::DisplayHelp);
    }
}
