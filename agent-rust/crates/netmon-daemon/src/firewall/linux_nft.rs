use std::net::IpAddr;
#[cfg(target_os = "linux")]
use std::process::{Command, Stdio};
use std::sync::Mutex;

#[cfg(target_os = "linux")]
use anyhow::Context;
use anyhow::Result;

use super::{FirewallConfig, FirewallDriver, FirewallStatus};

pub const NFT_TABLE_NAME: &str = "netmon";

#[cfg(target_os = "linux")]
fn resolve_nft_binary() -> &'static str {
    for candidate in ["/usr/sbin/nft", "/sbin/nft"] {
        if std::path::Path::new(candidate).is_file() {
            return candidate;
        }
    }
    "nft"
}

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
        .filter(|ip| ip.is_ipv4() && !cfg.protected_ips.contains(ip) && **ip != cfg.dns_server_ip)
        .map(ToString::to_string)
        .collect();
    let doh_v6: Vec<String> = cfg
        .doh_block_ips
        .iter()
        .filter(|ip| ip.is_ipv6() && !cfg.protected_ips.contains(ip) && **ip != cfg.dns_server_ip)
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
    out.push_str("        # Always allow loopback traffic\n");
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
            let nft_bin = resolve_nft_binary();
            let mut child = Command::new(nft_bin)
                .args(["-f", "-"])
                .stdin(Stdio::piped())
                .stdout(Stdio::piped())
                .stderr(Stdio::piped())
                .spawn()
                .with_context(|| format!("failed to execute {nft_bin} (is nftables installed and running with CAP_NET_ADMIN?)"))?;

            let mut write_err = None;
            if let Some(mut stdin) = child.stdin.take() {
                if let Err(e) = stdin.write_all(script.as_bytes()) {
                    // Record write error but still wait_with_output() to capture nft's real stderr
                    write_err = Some(e);
                }
            }

            let output = child
                .wait_with_output()
                .context("failed while waiting for nft")?;
            if !output.status.success() {
                let stderr = String::from_utf8_lossy(&output.stderr).trim().to_string();
                let msg = if stderr.is_empty() {
                    write_err
                        .map(|e| e.to_string())
                        .unwrap_or_else(|| "unknown nft error".to_string())
                } else {
                    stderr
                };
                *self.state.lock().unwrap_or_else(|e| e.into_inner()) = (false, Some(msg.clone()));
                anyhow::bail!("nft apply failed: {msg}");
            }
            if let Some(e) = write_err {
                *self.state.lock().unwrap_or_else(|e| e.into_inner()) = (false, Some(e.to_string()));
                anyhow::bail!("failed to write nftables script to stdin: {e}");
            }

            *self.state.lock().unwrap_or_else(|e| e.into_inner()) = (true, None);
            Ok(())
        }
        #[cfg(not(target_os = "linux"))]
        {
            let _ = script;
            anyhow::bail!("nftables backend is only supported on Linux")
        }
    }

    fn rollback(&self) -> Result<()> {
        #[cfg(target_os = "linux")]
        {
            let nft_bin = resolve_nft_binary();
            // Check table existence directly (avoids relying on locale-dependent stderr strings)
            let list_out = Command::new(nft_bin)
                .args(["list", "table", "inet", NFT_TABLE_NAME])
                .stdout(Stdio::null())
                .stderr(Stdio::null())
                .status()
                .with_context(|| format!("failed to execute {nft_bin} list table"))?;

            if list_out.success() {
                let output = Command::new(nft_bin)
                    .args(["delete", "table", "inet", NFT_TABLE_NAME])
                    .stdout(Stdio::piped())
                    .stderr(Stdio::piped())
                    .output()
                    .with_context(|| format!("failed to execute {nft_bin} delete table"))?;

                if !output.status.success() {
                    let msg = String::from_utf8_lossy(&output.stderr).trim().to_string();
                    *self.state.lock().unwrap_or_else(|e| e.into_inner()) =
                        (false, Some(msg.clone()));
                    anyhow::bail!("nft rollback failed: {msg}");
                }
            }

            *self.state.lock().unwrap_or_else(|e| e.into_inner()) = (false, None);
            Ok(())
        }
        #[cfg(not(target_os = "linux"))]
        {
            *self.state.lock().unwrap_or_else(|e| e.into_inner()) = (false, None);
            Ok(())
        }
    }

    fn status(&self) -> FirewallStatus {
        let (active, err) = self.state.lock().unwrap_or_else(|e| e.into_inner()).clone();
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
    fn generates_atomic_nftables_script_with_doh_v4_v6_and_exemptions() {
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
        assert!(script.contains("2606:4700:4700::1111"));
        assert!(script.contains("ip daddr @doh_ips_v4 tcp dport 443 drop"));
        assert!(script.contains("ip6 daddr @doh_ips_v6 tcp dport 443 drop"));
    }

    #[test]
    fn supports_ipv6_dns_server_and_non_standard_port() {
        let cfg = FirewallConfig::new(IpAddr::from_str("fd00::10").unwrap(), 5353);
        let script = build_nft_script(&cfg);
        assert!(script.contains("ip6 daddr fd00::10 udp dport 5353 accept"));
        assert!(script.contains("ip6 daddr fd00::10 tcp dport 5353 accept"));
    }
}
