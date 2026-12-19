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
#[command(name = "netmon-daemon", about = "NetworkMonitor DNS Lock & Firewall Daemon")]
struct Args {
    /// Directory containing credentials.json
    #[arg(long, default_value_os_t = default_cli_config_dir())]
    config_dir: PathBuf,

    /// Local IPC endpoint (Unix socket path on Unix, host:port on Windows)
    #[arg(long, default_value = DEFAULT_IPC_PATH)]
    socket: String,

    /// Explicit DNS server IP (overrides dnsServer in credentials.json when hostname is used)
    #[arg(long)]
    dns_ip: Option<IpAddr>,

    /// Protected control-plane/VPN IPs always exempted from blocking
    #[arg(long = "protected-ip")]
    protected_ips: Vec<IpAddr>,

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
    let api = ApiClient::new(&creds.server_url)?;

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
        if tokio::signal::ctrl_c().await.is_ok() {
            info!("Received SIGINT; shutting down daemon");
            shutdown_svc.request_shutdown();
        }
    });

    svc.run(args.socket).await
}
