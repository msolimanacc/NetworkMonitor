#!/usr/bin/env bash
set -euo pipefail

# macOS postinstall script for NetworkMonitor CLI (.pkg)

BIN_DIR="/usr/local/bin"
SHARE_DIR="/usr/local/share/networkmonitor"
CONFIG_DIR="/etc/netmon"
RUN_DIR="/var/run/netmon"
PLIST_DEST="/Library/LaunchDaemons/com.networkmonitor.daemon.plist"

mkdir -p "${CONFIG_DIR}" "${RUN_DIR}"
chmod 0700 "${CONFIG_DIR}"
chmod 0750 "${RUN_DIR}"

for bin in netmon-cli netmon-daemon; do
  if [[ -f "${BIN_DIR}/${bin}" ]]; then
    chmod 0755 "${BIN_DIR}/${bin}"
  fi
done

if [[ -f "${PLIST_DEST}" ]]; then
  chown root:wheel "${PLIST_DEST}"
  chmod 0644 "${PLIST_DEST}"
fi

# Safely register pf anchor without failing the package install if restricted
if [[ -f "${SHARE_DIR}/setup-pf-anchor.sh" ]]; then
  chmod 0755 "${SHARE_DIR}/setup-pf-anchor.sh"
  "${SHARE_DIR}/setup-pf-anchor.sh" || true
fi

# Start daemon only when already enrolled
if [[ -f "${CONFIG_DIR}/credentials.json" && -f "${PLIST_DEST}" ]]; then
  launchctl bootout system/com.networkmonitor.daemon >/dev/null 2>&1 || true
  launchctl bootstrap system "${PLIST_DEST}" >/dev/null 2>&1 || true
fi

exit 0
