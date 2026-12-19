use crate::state::TrayBadge;
use tracing::{info, warn};
use tray_icon::{Icon, TrayIcon, TrayIconBuilder};

/// Thin, headless-safe wrapper around `tray_icon::TrayIcon`.
/// Never panics if the host environment has no system tray (e.g., headless Linux CI/Docker).
pub struct SystemTray {
    icon: Option<TrayIcon>,
    last_badge: TrayBadge,
}

impl SystemTray {
    pub fn try_new(initial_badge: TrayBadge) -> Self {
        match build_tray(initial_badge) {
            Ok(tray) => {
                info!("System tray icon initialized");
                Self {
                    icon: Some(tray),
                    last_badge: initial_badge,
                }
            }
            Err(e) => {
                warn!(error = %e, "System tray unavailable; running window-only");
                Self {
                    icon: None,
                    last_badge: initial_badge,
                }
            }
        }
    }

    pub fn update_badge(&mut self, badge: TrayBadge) {
        if badge == self.last_badge {
            return;
        }
        self.last_badge = badge;
        if let Some(tray) = &self.icon {
            let (r, g, b, tooltip) = badge_style(badge);
            if let Ok(icon) = solid_icon(r, g, b) {
                let _ = tray.set_icon(Some(icon));
            }
            let _ = tray.set_tooltip(Some(tooltip));
        }
    }
}

fn badge_style(badge: TrayBadge) -> (u8, u8, u8, &'static str) {
    match badge {
        TrayBadge::ConnectedLocked => (34, 197, 94, "NetworkMonitor: Connected & DNS Locked"),
        TrayBadge::MonitorOrBypass => (245, 158, 11, "NetworkMonitor: Monitor / Bypass"),
        TrayBadge::LockdownOrDisconnected => (239, 68, 68, "NetworkMonitor: Lockdown / Disconnected"),
    }
}

fn solid_icon(r: u8, g: u8, b: u8) -> Result<Icon, String> {
    let size = 16usize;
    let mut rgba = Vec::with_capacity(size * size * 4);
    for _ in 0..(size * size) {
        rgba.extend_from_slice(&[r, g, b, 255]);
    }
    Icon::from_rgba(rgba, size as u32, size as u32).map_err(|e| e.to_string())
}

fn build_tray(badge: TrayBadge) -> Result<TrayIcon, String> {
    let (r, g, b, tooltip) = badge_style(badge);
    let icon = solid_icon(r, g, b)?;
    TrayIconBuilder::new()
        .with_tooltip(tooltip)
        .with_icon(icon)
        .build()
        .map_err(|e| e.to_string())
}
