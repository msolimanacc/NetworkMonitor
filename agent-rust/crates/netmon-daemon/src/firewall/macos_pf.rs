use std::sync::Mutex;

use anyhow::Result;

use super::{FirewallConfig, FirewallDriver, FirewallStatus};

pub const PF_ANCHOR_NAME: &str = "com.networkmonitor";
pub const PF_ANCHOR_PATH: &str = "/etc/pf.anchors/com.networkmonitor";

/// Generates a macOS `pf` anchor ruleset for `/etc/pf.anchors/com.networkmonitor`.
pub fn build_pf_anchor(cfg: &FirewallConfig) -> String {
    let mut out = String::new();
    out.push_str("# Managed by NetworkMonitor netmon-daemon\n");
    out.push_str(&format!("# Anchor: {PF_ANCHOR_NAME} ({PF_ANCHOR_PATH})\n"));
    out.push_str("# Ensure /etc/pf.conf includes:\n");
    out.push_str(&format!("#   anchor \"{PF_ANCHOR_NAME}\"\n"));
    out.push_str(&format!(
        "#   load anchor \"{PF_ANCHOR_NAME}\" from \"{PF_ANCHOR_PATH}\"\n\n"
    ));

    let filtered_doh: Vec<String> = cfg
        .doh_block_ips
        .iter()
        .filter(|ip| !cfg.protected_ips.contains(ip) && **ip != cfg.dns_server_ip)
        .map(ToString::to_string)
        .collect();

    if !filtered_doh.is_empty() {
        let ips = filtered_doh.join(", ");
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

    if !filtered_doh.is_empty() {
        out.push_str("\n# Block public DoH resolver IPs on port 443\n");
        out.push_str("block drop out quick proto { tcp, udp } to <netmon_doh> port 443\n");
    }

    out
}

pub fn pf_rules_reference_anchor(rules_output: &str, anchor_name: &str) -> bool {
    let needle = format!("anchor \"{anchor_name}\"");
    rules_output.lines().any(|line| {
        let trimmed = line.trim();
        !trimmed.starts_with('#') && trimmed.contains(&needle)
    })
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
            use std::fs::{self, OpenOptions};
            use std::io::Write;
            use std::os::unix::fs::OpenOptionsExt;
            use std::path::Path;
            use std::process::Command;

            // Verify main pf ruleset references our anchor so we never silently fail open
            let rules_out = Command::new("/sbin/pfctl").args(["-s", "rules"]).output()?;
            let rules_stdout = String::from_utf8_lossy(&rules_out.stdout);
            if !rules_out.status.success()
                || !pf_rules_reference_anchor(&rules_stdout, PF_ANCHOR_NAME)
            {
                let msg = format!(
                    "pf anchor '{PF_ANCHOR_NAME}' is not referenced in active pf rules. Add `anchor \"{PF_ANCHOR_NAME}\"` and `load anchor \"{PF_ANCHOR_NAME}\" from \"{PF_ANCHOR_PATH}\"` to /etc/pf.conf and reload with `pfctl -f /etc/pf.conf`."
                );
                *self.state.lock().unwrap_or_else(|e| e.into_inner()) = (false, Some(msg.clone()));
                anyhow::bail!("{msg}");
            }

            // Write anchor file atomically with O_CREAT | O_EXCL (prevents symlink attacks)
            let anchor_path = Path::new(PF_ANCHOR_PATH);
            let tmp_path = anchor_path
                .parent()
                .unwrap_or_else(|| Path::new("/etc/pf.anchors"))
                .join(format!(".{PF_ANCHOR_NAME}.{}.tmp", uuid::Uuid::new_v4().simple()));
            let write_res = (|| -> Result<()> {
                let mut f = OpenOptions::new()
                    .create_new(true)
                    .write(true)
                    .mode(0o644)
                    .open(&tmp_path)?;
                f.write_all(anchor.as_bytes())?;
                f.sync_all()?;
                drop(f);
                fs::rename(&tmp_path, anchor_path)?;
                Ok(())
            })();
            if let Err(e) = write_res {
                let _ = fs::remove_file(&tmp_path);
                *self.state.lock().unwrap_or_else(|e| e.into_inner()) = (false, Some(e.to_string()));
                return Err(e);
            }

            let output = Command::new("/sbin/pfctl")
                .args(["-a", PF_ANCHOR_NAME, "-f", PF_ANCHOR_PATH])
                .output()?;
            if !output.status.success() {
                let stderr = String::from_utf8_lossy(&output.stderr).trim().to_string();
                *self.state.lock().unwrap_or_else(|e| e.into_inner()) =
                    (false, Some(stderr.clone()));
                anyhow::bail!("pfctl apply failed: {stderr}");
            }

            // Ensure pf is enabled (fail if enabling fails for reasons other than already enabled)
            let info_out = Command::new("/sbin/pfctl").args(["-s", "info"]).output()?;
            let info_str = String::from_utf8_lossy(&info_out.stdout);
            if !info_str.contains("Status: Enabled") {
                let enable_out = Command::new("/sbin/pfctl").args(["-e"]).output()?;
                if !enable_out.status.success() {
                    let stderr = String::from_utf8_lossy(&enable_out.stderr).trim().to_string();
                    if !stderr.to_ascii_lowercase().contains("already enabled") {
                        *self.state.lock().unwrap_or_else(|e| e.into_inner()) =
                            (false, Some(stderr.clone()));
                        anyhow::bail!("failed to enable pf: {stderr}");
                    }
                }
            }

            *self.state.lock().unwrap_or_else(|e| e.into_inner()) = (true, None);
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
            use std::fs;
            use std::process::Command;
            let output = Command::new("/sbin/pfctl")
                .args(["-a", PF_ANCHOR_NAME, "-F", "all"])
                .output()?;
            if !output.status.success() {
                let stderr = String::from_utf8_lossy(&output.stderr).trim().to_string();
                *self.state.lock().unwrap_or_else(|e| e.into_inner()) =
                    (false, Some(stderr.clone()));
                anyhow::bail!("pfctl rollback failed: {stderr}");
            }
            let _ = fs::remove_file(PF_ANCHOR_PATH);
            *self.state.lock().unwrap_or_else(|e| e.into_inner()) = (false, None);
            Ok(())
        }
        #[cfg(not(target_os = "macos"))]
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

    #[test]
    fn detects_anchor_registration_in_pf_rules() {
        assert!(pf_rules_reference_anchor(
            "anchor \"com.networkmonitor\" all\n",
            PF_ANCHOR_NAME
        ));
        assert!(!pf_rules_reference_anchor(
            "# anchor \"com.networkmonitor\"\nscrub-anchor \"com.apple/*\" all\n",
            PF_ANCHOR_NAME
        ));
    }
}
