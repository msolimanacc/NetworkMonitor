#![cfg_attr(not(debug_assertions), windows_subsystem = "windows")]

mod app;
mod state;
mod tray;

use std::sync::Arc;

use app::NetMonApp;
use eframe::egui;
use tracing_subscriber::EnvFilter;

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
enum CliAction {
    Run,
    PrintVersion,
    PrintHelp,
}

fn parse_cli_action<I, S>(args: I) -> CliAction
where
    I: IntoIterator<Item = S>,
    S: AsRef<str>,
{
    for arg in args.into_iter().skip(1) {
        match arg.as_ref() {
            "--version" | "-V" => return CliAction::PrintVersion,
            "--help" | "-h" => return CliAction::PrintHelp,
            _ => {}
        }
    }
    CliAction::Run
}

fn version_text() -> String {
    format!("netmon-ui {}", env!("CARGO_PKG_VERSION"))
}

fn help_text() -> &'static str {
    "NetworkMonitor Desktop UI\n\n\
Usage: netmon-ui [OPTIONS]\n\n\
Options:\n\
  -h, --help     Print help information and exit\n\
  -V, --version  Print version information and exit\n"
}

fn main() -> eframe::Result<()> {
    match parse_cli_action(std::env::args()) {
        CliAction::PrintVersion => {
            println!("{}", version_text());
            return Ok(());
        }
        CliAction::PrintHelp => {
            print!("{}", help_text());
            return Ok(());
        }
        CliAction::Run => {}
    }

    tracing_subscriber::fmt()
        .with_env_filter(
            EnvFilter::try_from_default_env().unwrap_or_else(|_| EnvFilter::new("info")),
        )
        .init();

    let icon_rgba = tray::app_icon_rgba(tray::APP_ICON_SIZE);
    let window_icon = Arc::new(egui::IconData {
        rgba: icon_rgba,
        width: tray::APP_ICON_SIZE,
        height: tray::APP_ICON_SIZE,
    });

    let options = eframe::NativeOptions {
        viewport: egui::ViewportBuilder::default()
            .with_title("NetworkMonitor Desktop")
            .with_icon(window_icon)
            .with_inner_size([1080.0, 720.0])
            .with_min_inner_size([720.0, 480.0]),
        ..Default::default()
    };

    eframe::run_native(
        "NetworkMonitor",
        options,
        Box::new(|cc| Ok(Box::new(NetMonApp::new(cc)))),
    )
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn cli_action_parses_version_and_help_flags() {
        assert_eq!(parse_cli_action(["netmon-ui"]), CliAction::Run);
        assert_eq!(
            parse_cli_action(["netmon-ui", "--version"]),
            CliAction::PrintVersion
        );
        assert_eq!(
            parse_cli_action(["netmon-ui", "-V"]),
            CliAction::PrintVersion
        );
        assert_eq!(
            parse_cli_action(["netmon-ui", "--help"]),
            CliAction::PrintHelp
        );
        assert_eq!(parse_cli_action(["netmon-ui", "-h"]), CliAction::PrintHelp);
        assert_eq!(
            parse_cli_action(["netmon-ui", "--unknown-flag", "--version"]),
            CliAction::PrintVersion
        );
        assert_eq!(
            parse_cli_action(["netmon-ui", "--unknown-flag"]),
            CliAction::Run
        );
    }

    #[test]
    fn version_and_help_text_contain_expected_details() {
        let ver = version_text();
        assert_eq!(ver, format!("netmon-ui {}", env!("CARGO_PKG_VERSION")));
        let help = help_text();
        assert!(help.contains("Usage: netmon-ui"));
        assert!(help.contains("--version"));
        assert!(help.contains("--help"));
    }
}
