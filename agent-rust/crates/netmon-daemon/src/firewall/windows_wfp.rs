use std::net::{IpAddr, Ipv4Addr, Ipv6Addr};
use std::sync::Mutex;

use anyhow::Result;

use super::{FirewallConfig, FirewallDriver, FirewallStatus};

pub const WFP_RULE_PREFIX: &str = "NetworkMonitor-";

/// Structured rule representation suitable for Windows Defender Firewall (`netsh advfirewall`).
/// IMPORTANT: In Windows Defender Firewall, explicit Block rules ALWAYS override Allow rules.
/// Therefore, Block-DNS-DoT rules MUST use complement IP ranges that explicitly exclude
/// `dns_server_ip`, loopback (`127.0.0.1` / `::1`), and `protected_ips`.
#[derive(Debug, Clone, PartialEq, Eq)]
pub struct WindowsRuleSpec {
    pub name: String,
    pub action: &'static str,
    pub protocol: &'static str,
    pub remote_ip: String,
    pub remote_port: String,
}

/// Computes complement IPv4 ranges covering `[0.0.0.0..=255.255.255.255]` minus `excluded`.
pub fn ipv4_complement_ranges(excluded: &[Ipv4Addr]) -> Vec<(Ipv4Addr, Ipv4Addr)> {
    let mut vals: Vec<u32> = excluded.iter().map(|ip| u32::from(*ip)).collect();
    vals.sort_unstable();
    vals.dedup();

    let mut ranges = Vec::new();
    let mut cursor: u64 = 0;
    const MAX: u64 = u32::MAX as u64;

    for ex in vals {
        let ex_u64 = ex as u64;
        if cursor < ex_u64 {
            ranges.push((Ipv4Addr::from(cursor as u32), Ipv4Addr::from((ex_u64 - 1) as u32)));
        }
        cursor = ex_u64 + 1;
    }

    if cursor <= MAX {
        ranges.push((Ipv4Addr::from(cursor as u32), Ipv4Addr::from(u32::MAX)));
    }
    ranges
}

/// Computes complement IPv6 ranges covering `[::..=ffff:ffff:ffff:ffff:ffff:ffff:ffff:ffff]` minus `excluded`.
pub fn ipv6_complement_ranges(excluded: &[Ipv6Addr]) -> Vec<(Ipv6Addr, Ipv6Addr)> {
    let mut vals: Vec<u128> = excluded.iter().map(|ip| u128::from(*ip)).collect();
    vals.sort_unstable();
    vals.dedup();

    let mut ranges = Vec::new();
    let mut cursor: u128 = 0;
    let mut exhausted = false;

    for ex in vals {
        if exhausted {
            break;
        }
        if cursor < ex {
            ranges.push((Ipv6Addr::from(cursor), Ipv6Addr::from(ex - 1)));
        }
        if ex == u128::MAX {
            exhausted = true;
        } else {
            cursor = ex + 1;
        }
    }

    if !exhausted {
        ranges.push((Ipv6Addr::from(cursor), Ipv6Addr::from(u128::MAX)));
    }
    ranges
}

fn format_ranges<T: PartialEq + ToString>(ranges: &[(T, T)]) -> String {
    ranges
        .iter()
        .map(|(start, end)| {
            if start == end {
                start.to_string()
            } else {
                format!("{}-{}", start.to_string(), end.to_string())
            }
        })
        .collect::<Vec<_>>()
        .join(",")
}

pub fn build_windows_rule_specs(cfg: &FirewallConfig) -> Vec<WindowsRuleSpec> {
    let mut rules = vec![
        WindowsRuleSpec {
            name: format!("{WFP_RULE_PREFIX}Allow-Loopback"),
            action: "allow",
            protocol: "any",
            remote_ip: "127.0.0.1,::1".to_string(),
            remote_port: "any".to_string(),
        },
        WindowsRuleSpec {
            name: format!("{WFP_RULE_PREFIX}Allow-DNS-UDP"),
            action: "allow",
            protocol: "UDP",
            remote_ip: cfg.dns_server_ip.to_string(),
            remote_port: cfg.dns_port.to_string(),
        },
        WindowsRuleSpec {
            name: format!("{WFP_RULE_PREFIX}Allow-DNS-TCP"),
            action: "allow",
            protocol: "TCP",
            remote_ip: cfg.dns_server_ip.to_string(),
            remote_port: cfg.dns_port.to_string(),
        },
    ];

    if !cfg.protected_ips.is_empty() {
        let joined = cfg
            .protected_ips
            .iter()
            .map(ToString::to_string)
            .collect::<Vec<_>>()
            .join(",");
        rules.push(WindowsRuleSpec {
            name: format!("{WFP_RULE_PREFIX}Allow-Protected"),
            action: "allow",
            protocol: "any",
            remote_ip: joined,
            remote_port: "any".to_string(),
        });
    }

    // Build complement ranges excluding loopback, dns_server_ip, and protected_ips
    // so Block rules NEVER override Allow rules in Windows Defender Firewall.
    let mut exempt_v4 = vec![Ipv4Addr::LOCALHOST];
    let mut exempt_v6 = vec![Ipv6Addr::LOCALHOST];

    for ip in std::iter::once(&cfg.dns_server_ip).chain(cfg.protected_ips.iter()) {
        match ip {
            IpAddr::V4(v4) => exempt_v4.push(*v4),
            IpAddr::V6(v6) => exempt_v6.push(*v6),
        }
    }

    let block_v4 = format_ranges(&ipv4_complement_ranges(&exempt_v4));
    let block_v6 = format_ranges(&ipv6_complement_ranges(&exempt_v6));
    let block_remote_ip = match (block_v4.is_empty(), block_v6.is_empty()) {
        (false, false) => format!("{block_v4},{block_v6}"),
        (false, true) => block_v4,
        (true, false) => block_v6,
        (true, true) => String::new(),
    };

    if !block_remote_ip.is_empty() {
        rules.push(WindowsRuleSpec {
            name: format!("{WFP_RULE_PREFIX}Block-DNS-DoT-UDP"),
            action: "block",
            protocol: "UDP",
            remote_ip: block_remote_ip.clone(),
            remote_port: "53,853".to_string(),
        });
        rules.push(WindowsRuleSpec {
            name: format!("{WFP_RULE_PREFIX}Block-DNS-DoT-TCP"),
            action: "block",
            protocol: "TCP",
            remote_ip: block_remote_ip,
            remote_port: "53,853".to_string(),
        });
    }

    // Exclude protected IPs, dns_server_ip, loopback, and unspecified from DoH block list
    let filtered_doh: Vec<String> = cfg
        .doh_block_ips
        .iter()
        .filter(|ip| {
            !cfg.protected_ips.contains(ip)
                && **ip != cfg.dns_server_ip
                && !ip.is_loopback()
                && !ip.is_unspecified()
        })
        .map(ToString::to_string)
        .collect();

    if !filtered_doh.is_empty() {
        let joined = filtered_doh.join(",");
        rules.push(WindowsRuleSpec {
            name: format!("{WFP_RULE_PREFIX}Block-DoH-TCP-443"),
            action: "block",
            protocol: "TCP",
            remote_ip: joined.clone(),
            remote_port: "443".to_string(),
        });
        rules.push(WindowsRuleSpec {
            name: format!("{WFP_RULE_PREFIX}Block-DoH-UDP-443"),
            action: "block",
            protocol: "UDP",
            remote_ip: joined,
            remote_port: "443".to_string(),
        });
    }

    rules
}

/// Generates a strict, fail-fast PowerShell script applying the NetworkMonitor firewall policy.
/// Uses `$ErrorActionPreference = 'Stop'` and checks `$LASTEXITCODE` after every `netsh` call,
/// rolling back partial rules on any failure.
pub fn build_windows_firewall_script(cfg: &FirewallConfig) -> String {
    let mut out = String::new();
    out.push_str("# Managed by NetworkMonitor netmon-daemon (Windows WFP / Firewall)\n");
    out.push_str("$ErrorActionPreference = 'Stop'\n");
    out.push_str("try {\n");
    out.push_str("    ");
    out.push_str(&build_windows_rollback_script());
    out.push('\n');

    for rule in build_windows_rule_specs(cfg) {
        let mut cmd = format!(
            "    netsh advfirewall firewall add rule name=\"{}\" dir=out action={} protocol={} remoteip=\"{}\"",
            rule.name, rule.action, rule.protocol, rule.remote_ip
        );
        if rule.remote_port != "any" {
            cmd.push_str(&format!(" remoteport=\"{}\"", rule.remote_port));
        }
        cmd.push_str(" enable=yes profile=any\n");
        cmd.push_str(&format!(
            "    if ($LASTEXITCODE -ne 0) {{ throw \"netsh failed for rule '{}' with exit code $LASTEXITCODE\" }}\n",
            rule.name
        ));
        out.push_str(&cmd);
    }

    out.push_str("} catch {\n");
    out.push_str("    ");
    out.push_str(&build_windows_rollback_script());
    out.push_str("    throw\n");
    out.push_str("}\n");

    out
}

pub fn build_windows_rollback_script() -> String {
    format!(
        "Get-NetFirewallRule -DisplayName '{WFP_RULE_PREFIX}*' -ErrorAction SilentlyContinue | Remove-NetFirewallRule -ErrorAction SilentlyContinue\n"
    )
}

pub struct WindowsWfpDriver {
    state: Mutex<(bool, Option<String>)>,
}

impl Default for WindowsWfpDriver {
    fn default() -> Self {
        Self::new()
    }
}

impl WindowsWfpDriver {
    pub fn new() -> Self {
        Self {
            state: Mutex::new((false, None)),
        }
    }
}

impl FirewallDriver for WindowsWfpDriver {
    fn backend_name(&self) -> &'static str {
        "windows-wfp"
    }

    fn apply(&self, cfg: &FirewallConfig) -> Result<()> {
        let script = build_windows_firewall_script(cfg);
        #[cfg(target_os = "windows")]
        {
            use std::process::Command;
            let output = Command::new("powershell.exe")
                .args(["-NoProfile", "-NonInteractive", "-Command", &script])
                .output()?;
            if !output.status.success() {
                let stderr = String::from_utf8_lossy(&output.stderr).trim().to_string();
                *self.state.lock().unwrap_or_else(|e| e.into_inner()) =
                    (false, Some(stderr.clone()));
                anyhow::bail!("Windows firewall apply failed: {stderr}");
            }
            *self.state.lock().unwrap_or_else(|e| e.into_inner()) = (true, None);
            Ok(())
        }
        #[cfg(not(target_os = "windows"))]
        {
            let _ = script;
            anyhow::bail!("Windows WFP backend is only supported on Windows")
        }
    }

    fn rollback(&self) -> Result<()> {
        #[cfg(target_os = "windows")]
        {
            use std::process::Command;
            let script = build_windows_rollback_script();
            let output = Command::new("powershell.exe")
                .args(["-NoProfile", "-NonInteractive", "-Command", &script])
                .output()?;
            if !output.status.success() {
                let stderr = String::from_utf8_lossy(&output.stderr).trim().to_string();
                *self.state.lock().unwrap_or_else(|e| e.into_inner()) =
                    (false, Some(stderr.clone()));
                anyhow::bail!("Windows firewall rollback failed: {stderr}");
            }
            *self.state.lock().unwrap_or_else(|e| e.into_inner()) = (false, None);
            Ok(())
        }
        #[cfg(not(target_os = "windows"))]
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

    fn ip_in_range_list(target: IpAddr, range_csv: &str) -> bool {
        for part in range_csv.split(',') {
            let trimmed = part.trim();
            if let Some((start_s, end_s)) = trimmed.split_once('-') {
                match (IpAddr::from_str(start_s), IpAddr::from_str(end_s), target) {
                    (Ok(IpAddr::V4(s)), Ok(IpAddr::V4(e)), IpAddr::V4(t)) => {
                        if u32::from(t) >= u32::from(s) && u32::from(t) <= u32::from(e) {
                            return true;
                        }
                    }
                    (Ok(IpAddr::V6(s)), Ok(IpAddr::V6(e)), IpAddr::V6(t)) => {
                        if u128::from(t) >= u128::from(s) && u128::from(t) <= u128::from(e) {
                            return true;
                        }
                    }
                    _ => {}
                }
            } else if IpAddr::from_str(trimmed).ok() == Some(target) {
                return true;
            }
        }
        false
    }

    #[test]
    fn windows_block_rules_never_override_dns_loopback_or_protected_ips() {
        let dns_ip = IpAddr::from_str("192.0.2.10").unwrap();
        let protected = IpAddr::from_str("100.64.0.1").unwrap();
        let protected_doh = IpAddr::from_str("1.1.1.1").unwrap();
        let cfg = FirewallConfig::new(dns_ip, 53)
            .with_protected_ips(vec![protected, protected_doh])
            .with_doh_block_ips(vec![
                IpAddr::from_str("8.8.8.8").unwrap(),
                protected_doh,
                IpAddr::from_str("127.0.0.1").unwrap(),
                IpAddr::from_str("::1").unwrap(),
                IpAddr::from_str("0.0.0.0").unwrap(),
            ]);

        let specs = build_windows_rule_specs(&cfg);
        let block_udp = specs
            .iter()
            .find(|r| r.name == "NetworkMonitor-Block-DNS-DoT-UDP")
            .unwrap();

        // Must NOT match dns_server_ip, loopback, or protected IPs
        assert!(!ip_in_range_list(dns_ip, &block_udp.remote_ip));
        assert!(!ip_in_range_list(IpAddr::from_str("127.0.0.1").unwrap(), &block_udp.remote_ip));
        assert!(!ip_in_range_list(IpAddr::from_str("::1").unwrap(), &block_udp.remote_ip));
        assert!(!ip_in_range_list(protected, &block_udp.remote_ip));

        // MUST still block external public DNS resolvers
        assert!(ip_in_range_list(IpAddr::from_str("8.8.8.8").unwrap(), &block_udp.remote_ip));
        assert!(ip_in_range_list(IpAddr::from_str("9.9.9.9").unwrap(), &block_udp.remote_ip));
        assert!(ip_in_range_list(
            IpAddr::from_str("2001:4860:4860::8888").unwrap(),
            &block_udp.remote_ip
        ));

        // DoH block list must exclude protected 1.1.1.1, loopback, and unspecified IPs
        let block_doh = specs
            .iter()
            .find(|r| r.name == "NetworkMonitor-Block-DoH-TCP-443")
            .unwrap();
        assert!(!ip_in_range_list(protected_doh, &block_doh.remote_ip));
        assert!(!ip_in_range_list(IpAddr::from_str("127.0.0.1").unwrap(), &block_doh.remote_ip));
        assert!(!ip_in_range_list(IpAddr::from_str("::1").unwrap(), &block_doh.remote_ip));
        assert!(!ip_in_range_list(IpAddr::from_str("0.0.0.0").unwrap(), &block_doh.remote_ip));
        assert!(ip_in_range_list(IpAddr::from_str("8.8.8.8").unwrap(), &block_doh.remote_ip));

        // Script must enforce strict error handling, rollback on failure, and quoted comma lists
        let script = build_windows_firewall_script(&cfg);
        assert!(script.contains("$ErrorActionPreference = 'Stop'"));
        assert!(script.contains("$LASTEXITCODE -ne 0"));
        assert!(script.contains("Remove-NetFirewallRule"));
        assert!(script.contains("remoteip=\"127.0.0.1,::1\""));
        assert!(script.contains("remoteport=\"53,853\""));
    }
}
