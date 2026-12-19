use std::net::IpAddr;
use std::process::{Command, Stdio};
use std::sync::Mutex;

use anyhow::{Context, Result};

use super::{FirewallConfig, FirewallDriver, FirewallStatus};

pub const NFT_TABLE_NAME: &str = "netmon";

/// Generates an atomic `nftables` ruleset for `table inet netmon`.
/// Only touches the dedicated `netmon` table so existing host rules remain intact.
pub fn build_nft_script(cfg: &FirewallConfig) -> String {
    let mut out = String::new();
    out.push_str("# Managed by NetworkMonitor netmon-daemon\n");
    out.push_str(&format!("table inet {NFT_TABLE_NAME}\n"));
    out.push_str(&format!("flush table inet {NFT_TABLE_NAME}\n"));
    out.push_str(&format!("table inet {NFT_TABLE_NAME} {{\n"));

    let doh_v4: Vec<String> = cfg
        .doh_block_ips
        .iter()
        .filter(|ip| ip.is_ipv4())
        .map(ToString::to_string)
        .collect();
    let doh_v6: Vec<String> = cfg
        .doh_block_ips
        .iter()
        .filter(|ip| ip.is_ipv6())
        .map(ToString::to_string)
        .collect();

    if !doh_v4.is_empty() {
        out.push_str("    set doh_ips_v4 {\n");
        out.push_str("        type ipv4_addr\n");
        out.push_str(&format!("        elements = {{ {} }}\n", doh_v4.join(", ")));
        out.push_str("    }\n\n");
    }

    if !doh_v6.is_empty() {
        out.push_str("    set doh_ips_v6 {\n");
        out.push_str("        type ipv6_addr\n");
        out.push_str(&format!("        elements = {{ {} }}\n", doh_v6.join(", ")));
        out.push_str("    }\n\n");
    }

    out.push_str("    chain output {\n");
    out.push_str("        type filter hook output priority 0; policy accept;\n\n");
    out.push_str("        # Always allow loopback and DHCP/established control traffic\n");
    out.push_str("        oif \"lo\" accept\n");

    // Exempt protected IPs (NetBird management VPS, gateway, etc.)
    for ip in &cfg.protected_ips {
        match ip {
            IpAddr::V4(v4) => out.push_str(&format!("        ip daddr {v4} accept\n")),
            IpAddr::V6(v6) => out.push_str(&format!("        ip6 daddr {v6} accept\n")),
        }
    }

    // Allow DNS exclusively to configured NetworkMonitor server IP & port
    match cfg.dns_server_ip {
        IpAddr::V4(v4) => {
            out.push_str(&format!(
                "        ip daddr {v4} udp dport {} accept\n",
                cfg.dns_port
            ));
            out.push_str(&format!(
                "        ip daddr {v4} tcp dport {} accept\n",
                cfg.dns_port
            ));
        }
        IpAddr::V6(v6) => {
            out.push_str(&format!(
                "        ip6 daddr {v6} udp dport {} accept\n",
                cfg.dns_port
            ));
            out.push_str(&format!(
                "        ip6 daddr {v6} tcp dport {} accept\n",
                cfg.dns_port
            ));
        }
    }

    // Drop all other outbound DNS (53) and DoT (853)
    out.push_str("        udp dport { 53, 853 } drop\n");
    out.push_str("        tcp dport { 53, 853 } drop\n");

    // Drop outbound DoH resolver IPs on 443
    if !doh_v4.is_empty() {
        out.push_str("        ip daddr @doh_ips_v4 tcp dport 443 drop\n");
        out.push_str("        ip daddr @doh_ips_v4 udp dport 443 drop\n");
    }
    if !doh_v6.is_empty() {
        out.push_str("        ip6 daddr @doh_ips_v6 tcp dport 443 drop\n");
        out.push_str("        ip6 daddr @doh_ips_v6 udp dport 443 drop\n");
    }

    out.push_str("    }\n");
    out.push_str("}\n");
    out
}

pub struct LinuxNftDriver {
    state: Mutex<(bool, Option<String>)>,
}

impl Default for LinuxNftDriver {
    fn default() -> Self {
        Self::new()
    }
}

impl LinuxNftDriver {
    pub fn new() -> Self {
        Self {
            state: Mutex::new((false, None)),
        }
    }
}

impl FirewallDriver for LinuxNftDriver {
    fn backend_name(&self) -> &'static str {
        "linux-nftables"
    }

    fn apply(&self, cfg: &FirewallConfig) -> Result<()> {
        let script = build_nft_script(cfg);
        #[cfg(target_os = "linux")]
        {
            use std::io::Write;
            let mut child = Command::new("nft")
                .args(["-f", "-"])
                .stdin(Stdio::piped())
                .stdout(Stdio::piped())
                .stderr(Stdio::piped())
                .spawn()
                .context("failed to execute nft binary (is nftables installed and running as root?)")?;

            if let Some(mut stdin) = child.stdin.take() {
                stdin
                    .write_all(script.as_bytes())
                    .context("failed to write nftables script to stdin")?;
            }

            let output = child
                .wait_with_output()
                .context("failed while waiting for nft")?;
            if !output.status.success() {
                let stderr = String::from_utf8_lossy(&output.stderr).trim().to_string();
                *self.state.lock().unwrap() = (false, Some(stderr.clone()));
                anyhow::bail!("nft apply failed: {stderr}");
            }

            *self.state.lock().unwrap() = (true, None);
            Ok(())
        }
        #[cfg(not(target_os = "linux"))]
        {
            let _ = script;
            let _ = (Command::new, Stdio::piped);
            anyhow::bail!("nftables backend is only supported on Linux")
        }
    }

    fn rollback(&self) -> Result<()> {
        #[cfg(target_os = "linux")]
        {
            let output = Command::new("nft")
                .args(["delete", "table", "inet", NFT_TABLE_NAME])
                .stdout(Stdio::piped())
                .stderr(Stdio::piped())
                .output()
                .context("failed to execute nft delete table")?;

            // Ignore "No such file or directory" when table wasn't present
            if !output.status.success() {
                let stderr = String::from_utf8_lossy(&output.stderr);
                if !stderr.contains("No such file or directory") && !stderr.contains("does not exist") {
                    let msg = stderr.trim().to_string();
                    *self.state.lock().unwrap() = (false, Some(msg.clone()));
                    anyhow::bail!("nft rollback failed: {msg}");
                }
            }

            *self.state.lock().unwrap() = (false, None);
            Ok(())
        }
        #[cfg(not(target_os = "linux"))]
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
    use std::str::FromStr;

    #[test]
    fn generates_atomic_nftables_script_with_doh_and_exemptions() {
        let cfg = FirewallConfig::new(IpAddr::from_str("192.0.2.10").unwrap(), 53)
            .with_protected_ips(vec![IpAddr::from_str("198.51.100.25").unwrap()]);
        let script = build_nft_script(&cfg);

        assert!(script.contains("table inet netmon"));
        assert!(script.contains("flush table inet netmon"));
        assert!(script.contains("oif \"lo\" accept"));
        assert!(script.contains("ip daddr 198.51.100.25 accept"));
        assert!(script.contains("ip daddr 192.0.2.10 udp dport 53 accept"));
        assert!(script.contains("ip daddr 192.0.2.10 tcp dport 53 accept"));
        assert!(script.contains("udp dport { 53, 853 } drop"));
        assert!(script.contains("tcp dport { 53, 853 } drop"));
        assert!(script.contains("1.1.1.1"));
        assert!(script.contains("8.8.8.8"));
        assert!(script.contains("9.9.9.9"));
        assert!(script.contains("208.67.220.220"));
        assert!(script.contains("ip daddr @doh_ips_v4 tcp dport 443 drop"));
        assert!(script.contains("ip daddr @doh_ips_v4 udp dport 443 drop"));
    }

    #[test]
    fn supports_ipv6_dns_server_and_non_standard_port() {
        let cfg = FirewallConfig::new(IpAddr::from_str("fd00::10").unwrap(), 5353);
        let script = build_nft_script(&cfg);
        assert!(script.contains("ip6 daddr fd00::10 udp dport 5353 accept"));
        assert!(script.contains("ip6 daddr fd00::10 tcp dport 5353 accept"));
    }
}
