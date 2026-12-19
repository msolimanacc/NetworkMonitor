use std::sync::Mutex;

use anyhow::Result;

use super::{FirewallConfig, FirewallDriver, FirewallStatus};

pub const WFP_RULE_PREFIX: &str = "NetworkMonitor-";

/// Structured rule representation suitable for Windows Filtering Platform (WFP)
/// or Windows Defender Firewall (`netsh advfirewall`).
#[derive(Debug, Clone, PartialEq, Eq)]
pub struct WindowsRuleSpec {
    pub name: String,
    pub action: &'static str,
    pub protocol: &'static str,
    pub remote_ip: String,
    pub remote_port: String,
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

    rules.push(WindowsRuleSpec {
        name: format!("{WFP_RULE_PREFIX}Block-DNS-DoT-UDP"),
        action: "block",
        protocol: "UDP",
        remote_ip: "any".to_string(),
        remote_port: "53,853".to_string(),
    });
    rules.push(WindowsRuleSpec {
        name: format!("{WFP_RULE_PREFIX}Block-DNS-DoT-TCP"),
        action: "block",
        protocol: "TCP",
        remote_ip: "any".to_string(),
        remote_port: "53,853".to_string(),
    });

    if !cfg.doh_block_ips.is_empty() {
        let joined = cfg
            .doh_block_ips
            .iter()
            .map(ToString::to_string)
            .collect::<Vec<_>>()
            .join(",");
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

/// Generates an idempotent PowerShell script applying the NetworkMonitor WFP / firewall policy.
pub fn build_windows_firewall_script(cfg: &FirewallConfig) -> String {
    let mut out = String::new();
    out.push_str("# Managed by NetworkMonitor netmon-daemon (Windows WFP / Firewall)\n");
    out.push_str(&build_windows_rollback_script());
    out.push('\n');

    for rule in build_windows_rule_specs(cfg) {
        let mut cmd = format!(
            "netsh advfirewall firewall add rule name=\"{}\" dir=out action={} protocol={} remoteip={}",
            rule.name, rule.action, rule.protocol, rule.remote_ip
        );
        if rule.remote_port != "any" {
            cmd.push_str(&format!(" remoteport={}", rule.remote_port));
        }
        cmd.push_str(" enable=yes profile=any");
        out.push_str(&cmd);
        out.push('\n');
    }

    out
}

pub fn build_windows_rollback_script() -> String {
    format!(
        "Get-NetFirewallRule -DisplayName '{WFP_RULE_PREFIX}*' -ErrorAction SilentlyContinue | Remove-NetFirewallRule\n"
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
                *self.state.lock().unwrap() = (false, Some(stderr.clone()));
                anyhow::bail!("Windows firewall apply failed: {stderr}");
            }
            *self.state.lock().unwrap() = (true, None);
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
                *self.state.lock().unwrap() = (false, Some(stderr.clone()));
                anyhow::bail!("Windows firewall rollback failed: {stderr}");
            }
            *self.state.lock().unwrap() = (false, None);
            Ok(())
        }
        #[cfg(not(target_os = "windows"))]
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
    fn generates_windows_wfp_script_with_dns_dot_and_doh_rules() {
        let cfg = FirewallConfig::new(IpAddr::from_str("192.0.2.10").unwrap(), 53)
            .with_protected_ips(vec![IpAddr::from_str("100.64.0.1").unwrap()]);
        let script = build_windows_firewall_script(&cfg);

        assert!(script.contains("NetworkMonitor-Allow-Loopback"));
        assert!(script.contains("NetworkMonitor-Allow-DNS-UDP"));
        assert!(script.contains("remoteip=192.0.2.10 remoteport=53"));
        assert!(script.contains("NetworkMonitor-Allow-Protected"));
        assert!(script.contains("remoteip=100.64.0.1"));
        assert!(script.contains("NetworkMonitor-Block-DNS-DoT-UDP"));
        assert!(script.contains("remoteport=53,853"));
        assert!(script.contains("NetworkMonitor-Block-DoH-TCP-443"));
        assert!(script.contains("1.1.1.1"));
        assert!(script.contains("8.8.8.8"));
        assert!(script.contains("Remove-NetFirewallRule"));
    }
}
