pub mod linux_nft;
pub mod macos_pf;
pub mod windows_wfp;

use std::net::IpAddr;
use std::str::FromStr;
use std::sync::{Arc, Mutex};

use anyhow::Result;

/// Built-in public DoH resolver IPv4 & IPv6 addresses blocked on port 443 (TCP/UDP).
pub const PUBLIC_DOH_IPS: &[&str] = &[
    // IPv4
    "1.1.1.1",
    "1.0.0.1",
    "8.8.8.8",
    "8.8.4.4",
    "9.9.9.9",
    "149.112.112.112",
    "208.67.222.222",
    "208.67.220.220",
    // IPv6
    "2606:4700:4700::1111",
    "2606:4700:4700::1001",
    "2001:4860:4860::8888",
    "2001:4860:4860::8844",
    "2620:fe::fe",
    "2620:fe::9",
    "2620:119:35::35",
    "2620:119:53::53",
];

#[derive(Debug, Clone, PartialEq, Eq)]
pub struct FirewallConfig {
    pub dns_server_ip: IpAddr,
    pub dns_port: u16,
    pub protected_ips: Vec<IpAddr>,
    pub doh_block_ips: Vec<IpAddr>,
}

impl FirewallConfig {
    pub fn new(dns_server_ip: IpAddr, dns_port: u16) -> Self {
        Self {
            dns_server_ip,
            dns_port: if dns_port == 0 { 53 } else { dns_port },
            protected_ips: Vec::new(),
            doh_block_ips: default_doh_ips(),
        }
    }

    pub fn with_protected_ips(mut self, ips: Vec<IpAddr>) -> Self {
        self.protected_ips = ips;
        self
    }

    pub fn with_doh_block_ips(mut self, ips: Vec<IpAddr>) -> Self {
        self.doh_block_ips = ips;
        self
    }
}

pub fn default_doh_ips() -> Vec<IpAddr> {
    PUBLIC_DOH_IPS
        .iter()
        .filter_map(|s| IpAddr::from_str(s).ok())
        .collect()
}

#[derive(Debug, Clone, PartialEq, Eq)]
pub struct FirewallStatus {
    pub active: bool,
    pub dns_locked: bool,
    pub backend: String,
    pub last_error: Option<String>,
}

pub trait FirewallDriver: Send + Sync {
    fn backend_name(&self) -> &'static str;
    fn apply(&self, cfg: &FirewallConfig) -> Result<()>;
    fn rollback(&self) -> Result<()>;
    fn status(&self) -> FirewallStatus;
}

pub fn default_platform_driver() -> Box<dyn FirewallDriver> {
    #[cfg(target_os = "linux")]
    {
        Box::new(linux_nft::LinuxNftDriver::new())
    }
    #[cfg(target_os = "macos")]
    {
        Box::new(macos_pf::MacOsPfDriver::new())
    }
    #[cfg(target_os = "windows")]
    {
        Box::new(windows_wfp::WindowsWfpDriver::new())
    }
    #[cfg(not(any(target_os = "linux", target_os = "macos", target_os = "windows")))]
    {
        Box::new(UnsupportedFirewallDriver)
    }
}

pub struct UnsupportedFirewallDriver;

impl FirewallDriver for UnsupportedFirewallDriver {
    fn backend_name(&self) -> &'static str {
        "unsupported"
    }

    fn apply(&self, _cfg: &FirewallConfig) -> Result<()> {
        anyhow::bail!("No native firewall backend is available for this operating system")
    }

    fn rollback(&self) -> Result<()> {
        Ok(())
    }

    fn status(&self) -> FirewallStatus {
        FirewallStatus {
            active: false,
            dns_locked: false,
            backend: "unsupported".to_string(),
            last_error: Some("Unsupported platform".to_string()),
        }
    }
}

#[derive(Debug, Default)]
struct MockState {
    active: bool,
    apply_count: usize,
    rollback_count: usize,
    last_config: Option<FirewallConfig>,
    last_error: Option<String>,
}

#[derive(Debug, Clone, Default)]
pub struct MockFirewallDriver {
    state: Arc<Mutex<MockState>>,
}

impl MockFirewallDriver {
    pub fn new() -> Self {
        Self::default()
    }

    pub fn apply_count(&self) -> usize {
        self.state.lock().unwrap_or_else(|e| e.into_inner()).apply_count
    }

    pub fn rollback_count(&self) -> usize {
        self.state.lock().unwrap_or_else(|e| e.into_inner()).rollback_count
    }

    pub fn last_config(&self) -> Option<FirewallConfig> {
        self.state.lock().unwrap_or_else(|e| e.into_inner()).last_config.clone()
    }

    pub fn is_active(&self) -> bool {
        self.state.lock().unwrap_or_else(|e| e.into_inner()).active
    }
}

impl FirewallDriver for MockFirewallDriver {
    fn backend_name(&self) -> &'static str {
        "mock"
    }

    fn apply(&self, cfg: &FirewallConfig) -> Result<()> {
        let mut st = self.state.lock().unwrap_or_else(|e| e.into_inner());
        st.active = true;
        st.apply_count += 1;
        st.last_config = Some(cfg.clone());
        st.last_error = None;
        Ok(())
    }

    fn rollback(&self) -> Result<()> {
        let mut st = self.state.lock().unwrap_or_else(|e| e.into_inner());
        st.active = false;
        st.rollback_count += 1;
        st.last_error = None;
        Ok(())
    }

    fn status(&self) -> FirewallStatus {
        let st = self.state.lock().unwrap_or_else(|e| e.into_inner());
        FirewallStatus {
            active: st.active,
            dns_locked: st.active,
            backend: "mock".to_string(),
            last_error: st.last_error.clone(),
        }
    }
}
