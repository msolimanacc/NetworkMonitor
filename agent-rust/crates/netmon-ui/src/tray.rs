use std::panic::{catch_unwind, AssertUnwindSafe};

use crate::state::TrayBadge;
use tracing::{info, warn};
use tray_icon::{Icon, TrayIcon, TrayIconBuilder};

pub const APP_ICON_SIZE: u32 = 64;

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

fn shield_half_width(y: f32) -> f32 {
    if !(-0.88..=0.90).contains(&y) {
        0.0
    } else if y < -0.58 {
        // Slightly curved top shoulder
        let t = ((y + 0.88) / 0.30).clamp(0.0, 1.0);
        0.72 * (0.45 + 0.55 * t.sqrt())
    } else if y < 0.08 {
        // Straight/slightly tapering upper body
        let t = ((y + 0.58) / 0.66).clamp(0.0, 1.0);
        0.72 - 0.04 * t
    } else {
        // Pointed lower shield curve down to y = 0.90
        let t = ((y - 0.08) / 0.82).clamp(0.0, 1.0);
        0.68 * (1.0 - t * t).max(0.0)
    }
}

/// Procedurally renders a clean `size x size` RGBA shield icon (zero external image deps).
/// Palette matches the NetworkMonitor brand: dark slate `#0F172A`, sky `#38BDF8`, emerald `#22C55E`.
pub fn app_icon_rgba(size: u32) -> Vec<u8> {
    let side = size as usize;
    let mut rgba = vec![0u8; side * side * 4];
    let inv = 1.0 / (size.max(1) as f32);

    for py in 0..side {
        for px in 0..side {
            // Normalized coordinates in [-1.0, 1.0]
            let x = (px as f32 + 0.5) * inv * 2.0 - 1.0;
            let y = (py as f32 + 0.5) * inv * 2.0 - 1.0;
            let ax = x.abs();

            let edge_hw = shield_half_width(y);
            if edge_hw <= 0.0 || ax > edge_hw {
                continue;
            }

            let dist_y_top = (y + 0.88).abs();
            let is_border = (edge_hw - ax) < 0.095 || dist_y_top < 0.095 || y > 0.78;

            // Inner padlock/shield-core emblem
            let in_lock_body = ax <= 0.25 && (-0.02..=0.38).contains(&y);
            let shackle_r = (x * x + (y + 0.04) * (y + 0.04)).sqrt();
            let in_shackle = y < -0.01 && (0.11..=0.20).contains(&shackle_r);
            let in_keyhole = (x * x + (y - 0.14) * (y - 0.14)).sqrt() <= 0.065
                || (ax <= 0.032 && (0.14..=0.28).contains(&y));

            let (r, g, b, a) = if is_border {
                // Sky-to-emerald vertical gradient border (#38BDF8 -> #22C55E)
                let t = ((y + 0.88) / 1.78).clamp(0.0, 1.0);
                let r = (56.0 + (34.0 - 56.0) * t).round() as u8;
                let g = (189.0 + (197.0 - 189.0) * t).round() as u8;
                let b = (248.0 + (94.0 - 248.0) * t).round() as u8;
                (r, g, b, 255)
            } else if in_keyhole {
                (15, 23, 42, 255)
            } else if in_lock_body || in_shackle {
                (34, 197, 94, 255)
            } else {
                // Dark slate fill (#0F172A)
                (15, 23, 42, 255)
            };

            let idx = (py * side + px) * 4;
            rgba[idx] = r;
            rgba[idx + 1] = g;
            rgba[idx + 2] = b;
            rgba[idx + 3] = a;
        }
    }

    rgba
}

#[cfg(any(target_os = "linux", test))]
fn has_display_env(display: Option<&std::ffi::OsStr>, wayland: Option<&std::ffi::OsStr>) -> bool {
    let non_empty = |v: Option<&std::ffi::OsStr>| v.is_some_and(|s| !s.is_empty());
    non_empty(display) || non_empty(wayland)
}

fn catch_tray_panic<T, F>(f: F) -> Result<T, String>
where
    F: FnOnce() -> Result<T, String>,
{
    match catch_unwind(AssertUnwindSafe(f)) {
        Ok(res) => res,
        Err(payload) => {
            let msg = payload
                .downcast_ref::<&str>()
                .map(|s| (*s).to_string())
                .or_else(|| payload.downcast_ref::<String>().cloned())
                .unwrap_or_else(|| "tray icon initialization panicked".to_string());
            Err(msg)
        }
    }
}

fn build_tray(badge: TrayBadge) -> Result<TrayIcon, String> {
    #[cfg(target_os = "linux")]
    {
        let display = std::env::var_os("DISPLAY");
        let wayland = std::env::var_os("WAYLAND_DISPLAY");
        if !has_display_env(display.as_deref(), wayland.as_deref()) {
            return Err("no display".to_string());
        }
    }

    let (r, g, b, tooltip) = badge_style(badge);
    let icon = solid_icon(r, g, b)?;
    catch_tray_panic(|| {
        TrayIconBuilder::new()
            .with_tooltip(tooltip)
            .with_icon(icon)
            .build()
            .map_err(|e| e.to_string())
    })
}

#[cfg(test)]
mod tests {
    use super::*;
    use std::ffi::OsStr;

    #[test]
    fn procedural_icon_has_expected_dimensions_and_alpha() {
        let rgba = app_icon_rgba(APP_ICON_SIZE);
        assert_eq!(rgba.len(), (APP_ICON_SIZE * APP_ICON_SIZE * 4) as usize);

        let opaque_pixels = rgba.as_chunks::<4>().0.iter().filter(|px| px[3] > 0).count();
        assert!(opaque_pixels > 0, "icon must contain visible opaque pixels");

        // Corners lie outside the shield silhouette and should stay transparent
        assert_eq!(rgba[3], 0, "top-left corner should be transparent");
        let top_right = ((APP_ICON_SIZE - 1) * 4 + 3) as usize;
        assert_eq!(rgba[top_right], 0, "top-right corner should be transparent");

        // Center pixel should be opaque
        let mid = ((APP_ICON_SIZE / 2) * APP_ICON_SIZE + (APP_ICON_SIZE / 2)) as usize * 4;
        assert_eq!(rgba[mid + 3], 255, "center pixel should be opaque");
    }

    #[test]
    fn display_env_check_handles_missing_and_empty_values() {
        assert!(!has_display_env(None, None));
        assert!(!has_display_env(Some(OsStr::new("")), None));
        assert!(!has_display_env(None, Some(OsStr::new(""))));
        assert!(has_display_env(Some(OsStr::new(":0")), None));
        assert!(has_display_env(None, Some(OsStr::new("wayland-0"))));
        assert!(has_display_env(
            Some(OsStr::new(":0")),
            Some(OsStr::new("wayland-0"))
        ));
    }

    #[test]
    fn catch_tray_panic_converts_panics_to_err() {
        let res: Result<(), String> = catch_tray_panic(|| panic!("missing AppIndicator"));
        assert_eq!(res.unwrap_err(), "missing AppIndicator");

        let ok: Result<u8, String> = catch_tray_panic(|| Ok(7));
        assert_eq!(ok.unwrap(), 7);
    }

    #[test]
    fn system_tray_try_new_never_panics_in_headless_env() {
        let mut tray = SystemTray::try_new(TrayBadge::LockdownOrDisconnected);
        #[cfg(target_os = "linux")]
        if !has_display_env(
            std::env::var_os("DISPLAY").as_deref(),
            std::env::var_os("WAYLAND_DISPLAY").as_deref(),
        ) {
            assert!(tray.icon.is_none());
        }
        tray.update_badge(TrayBadge::ConnectedLocked);
        assert_eq!(tray.last_badge, TrayBadge::ConnectedLocked);
    }
}
