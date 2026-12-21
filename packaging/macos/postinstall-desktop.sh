#!/usr/bin/env bash
set -euo pipefail

# macOS postinstall script for NetworkMonitor Desktop (.pkg)

APP_MACOS="/Applications/NetworkMonitor.app/Contents/MacOS"
APP_RESOURCES="/Applications/NetworkMonitor.app/Contents/Resources"
BIN_DIR="/usr/local/bin"
CONFIG_DIR="/etc/netmon"
RUN_DIR="/var/run/netmon"
PLIST_DEST="/Library/LaunchDaemons/com.networkmonitor.daemon.plist"

mkdir -p "${BIN_DIR}" "${CONFIG_DIR}" "${RUN_DIR}"
chmod 0700 "${CONFIG_DIR}"
chmod 0750 "${RUN_DIR}"

if [[ -f "${APP_MACOS}/netmon-cli" ]]; then
  chmod 0755 "${APP_MACOS}/netmon-cli"
  ln -sf "${APP_MACOS}/netmon-cli" "${BIN_DIR}/netmon-cli"
fi

if [[ -f "${APP_MACOS}/netmon-daemon" ]]; then
  chmod 0755 "${APP_MACOS}/netmon-daemon"
  ln -sf "${APP_MACOS}/netmon-daemon" "${BIN_DIR}/netmon-daemon"
fi

if [[ -f "${APP_MACOS}/netmon-ui" ]]; then
  chmod 0755 "${APP_MACOS}/netmon-ui"
fi

# Install LaunchDaemon plist pointing to /etc/netmon (matches default_cli_config_dir)
if [[ -f "${APP_RESOURCES}/com.networkmonitor.daemon.plist" ]]; then
  cp -f "${APP_RESOURCES}/com.networkmonitor.daemon.plist" "${PLIST_DEST}"
  chown root:wheel "${PLIST_DEST}"
  chmod 0644 "${PLIST_DEST}"
fi

# Safely register pf anchor without failing the package install if restricted
if [[ -x "${APP_RESOURCES}/setup-pf-anchor.sh" ]]; then
  "${APP_RESOURCES}/setup-pf-anchor.sh" || true
fi

# Start daemon only when already enrolled
if [[ -f "${CONFIG_DIR}/credentials.json" && -f "${PLIST_DEST}" ]]; then
  launchctl bootout system/com.networkmonitor.daemon >/dev/null 2>&1 || true
  launchctl bootstrap system "${PLIST_DEST}" >/dev/null 2>&1 || true
fi

exit 0
