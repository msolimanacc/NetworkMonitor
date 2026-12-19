use std::sync::Mutex;

use anyhow::Result;

use super::{FirewallConfig, FirewallDriver, FirewallStatus};

pub const PF_ANCHOR_NAME: &str = "com.networkmonitor";
pub const PF_ANCHOR_PATH: &str = "/etc/pf.anchors/com.networkmonitor";

/// Generates a macOS `pf` anchor ruleset for `/etc/pf.anchors/com.networkmonitor`.
pub fn build_pf_anchor(cfg: &FirewallConfig) -> String {
    let mut out = String::new();
    out.push_str("# Managed by NetworkMonitor netmon-daemon\n");
    out.push_str(&format!("# Anchor: {PF_ANCHOR_NAME} ({PF_ANCHOR_PATH})\n\n"));

    if !cfg.doh_block_ips.is_empty() {
        let ips = cfg
            .doh_block_ips
            .iter()
            .map(ToString::to_string)
            .collect::<Vec<_>>()
            .join(", ");
        out.push_str(&format!("table <netmon_doh> const {{ {ips} }}\n\n"));
    }

    out.push_str("# Always allow loopback\n");
    out.push_str("pass quick on lo0 all\n\n");

    if !cfg.protected_ips.is_empty() {
        out.push_str("# Exempt protected control/VPN IPs\n");
        for ip in &cfg.protected_ips {
            out.push_str(&format!("pass out quick to {ip} all\n"));
        }
        out.push('\n');
    }

    out.push_str("# Allow DNS solely to NetworkMonitor server\n");
    out.push_str(&format!(
        "pass out quick proto {{ udp, tcp }} to {} port {}\n\n",
        cfg.dns_server_ip, cfg.dns_port
    ));

    out.push_str("# Block all other outbound DNS (53) and DoT (853)\n");
    out.push_str("block drop out quick proto { udp, tcp } to any port { 53, 853 }\n");

    if !cfg.doh_block_ips.is_empty() {
        out.push_str("\n# Block public DoH resolver IPs on port 443\n");
        out.push_str("block drop out quick proto { tcp, udp } to <netmon_doh> port 443\n");
    }

    out
}

pub struct MacOsPfDriver {
    state: Mutex<(bool, Option<String>)>,
}

impl Default for MacOsPfDriver {
    fn default() -> Self {
        Self::new()
    }
}

impl MacOsPfDriver {
    pub fn new() -> Self {
        Self {
            state: Mutex::new((false, None)),
        }
    }
}

impl FirewallDriver for MacOsPfDriver {
    fn backend_name(&self) -> &'static str {
        "macos-pf"
    }

    fn apply(&self, cfg: &FirewallConfig) -> Result<()> {
        let anchor = build_pf_anchor(cfg);
        #[cfg(target_os = "macos")]
        {
            use std::fs;
            use std::process::Command;

            fs::write(PF_ANCHOR_PATH, &anchor)?;
            let output = Command::new("pfctl")
                .args(["-a", PF_ANCHOR_NAME, "-f", PF_ANCHOR_PATH])
                .output()?;
            if !output.status.success() {
                let stderr = String::from_utf8_lossy(&output.stderr).trim().to_string();
                *self.state.lock().unwrap() = (false, Some(stderr.clone()));
                anyhow::bail!("pfctl apply failed: {stderr}");
            }
            let _ = Command::new("pfctl").args(["-e"]).output();
            *self.state.lock().unwrap() = (true, None);
            Ok(())
        }
        #[cfg(not(target_os = "macos"))]
        {
            let _ = anchor;
            anyhow::bail!("macOS pf backend is only supported on macOS")
        }
    }

    fn rollback(&self) -> Result<()> {
        #[cfg(target_os = "macos")]
        {
            use std::process::Command;
            let output = Command::new("pfctl")
                .args(["-a", PF_ANCHOR_NAME, "-F", "all"])
                .output()?;
            if !output.status.success() {
                let stderr = String::from_utf8_lossy(&output.stderr).trim().to_string();
                *self.state.lock().unwrap() = (false, Some(stderr.clone()));
                anyhow::bail!("pfctl rollback failed: {stderr}");
            }
            *self.state.lock().unwrap() = (false, None);
            Ok(())
        }
        #[cfg(not(target_os = "macos"))]
        {
            *self.state.lock().unwrap() = (false, None);
            Ok(())
        }
    }

    fn status(&self) -> FirewallStatus {
        let (active, err) = self.state.lock().unwrap().clone();
        FirewallStatus {
            active,
            dns_locked: active,
            backend: self.backend_name().to_string(),
            last_error: err,
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use std::net::IpAddr;
    use std::str::FromStr;

    #[test]
    fn generates_macos_pf_anchor_rules() {
        let cfg = FirewallConfig::new(IpAddr::from_str("192.0.2.10").unwrap(), 53)
            .with_protected_ips(vec![IpAddr::from_str("192.0.2.10").unwrap()]);
        let pf = build_pf_anchor(&cfg);

        assert!(pf.contains("/etc/pf.anchors/com.networkmonitor"));
        assert!(pf.contains("table <netmon_doh> const"));
        assert!(pf.contains("pass quick on lo0 all"));
        assert!(pf.contains("pass out quick to 192.0.2.10 all"));
        assert!(pf.contains("pass out quick proto { udp, tcp } to 192.0.2.10 port 53"));
        assert!(pf.contains("block drop out quick proto { udp, tcp } to any port { 53, 853 }"));
        assert!(pf.contains("block drop out quick proto { tcp, udp } to <netmon_doh> port 443"));
        assert!(pf.contains("1.1.1.1"));
        assert!(pf.contains("9.9.9.9"));
    }
}
