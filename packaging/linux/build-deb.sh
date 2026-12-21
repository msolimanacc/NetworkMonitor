#!/usr/bin/env bash
set -euo pipefail

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
REPO_ROOT="$(cd "$SCRIPT_DIR/../.." && pwd)"
ASSETS_DIR="$REPO_ROOT/packaging/assets"

read_cargo_version() {
  python3 - "$REPO_ROOT/agent-rust/Cargo.toml" <<'PY'
import re, sys
text = open(sys.argv[1], "r", encoding="utf-8").read()
m = re.search(r'^\[workspace\.package\][^\[]*?^version\s*=\s*"([^"]+)"', text, re.M | re.S)
if not m:
    raise SystemExit("Could not find workspace.package.version in Cargo.toml")
print(m.group(1))
PY
}

VERSION="${1:-$(read_cargo_version)}"
BIN_DIR="${2:-$REPO_ROOT/agent-rust/target/release}"
OUT_DIR="${3:-$REPO_ROOT/dist/linux}"
DEB_ARCH="${4:-}"

if [[ -z "$DEB_ARCH" ]]; then
  if command -v dpkg >/dev/null 2>&1; then
    DEB_ARCH="$(dpkg --print-architecture)"
  else
    case "$(uname -m)" in
      x86_64) DEB_ARCH="amd64" ;;
      aarch64|arm64) DEB_ARCH="arm64" ;;
      armv7l) DEB_ARCH="armhf" ;;
      *) DEB_ARCH="$(uname -m)" ;;
    esac
  fi
fi

for bin in netmon-ui netmon-daemon netmon-cli; do
  if [[ ! -f "$BIN_DIR/$bin" ]]; then
    echo "ERROR: missing binary: $BIN_DIR/$bin" >&2
    exit 1
  fi
done

mkdir -p "$OUT_DIR/desktop" "$OUT_DIR/cli"
STAGE_ROOT="$(mktemp -d)"
trap 'rm -rf "$STAGE_ROOT"' EXIT

# ---------------------------------------------------------------------------
# 1. Desktop package: networkmonitor-desktop_<ver>_<deb_arch>.deb
# ---------------------------------------------------------------------------
DESK_DIR="$STAGE_ROOT/desktop"
mkdir -p \
  "$DESK_DIR/DEBIAN" \
  "$DESK_DIR/usr/bin" \
  "$DESK_DIR/usr/lib/systemd/system" \
  "$DESK_DIR/usr/share/applications" \
  "$DESK_DIR/usr/share/metainfo" \
  "$DESK_DIR/usr/share/icons/hicolor/scalable/apps" \
  "$DESK_DIR/etc/netmon"

chmod 0700 "$DESK_DIR/etc/netmon"

install -m 0755 "$BIN_DIR/netmon-ui" "$DESK_DIR/usr/bin/netmon-ui"
install -m 0755 "$BIN_DIR/netmon-daemon" "$DESK_DIR/usr/bin/netmon-daemon"
install -m 0755 "$BIN_DIR/netmon-cli" "$DESK_DIR/usr/bin/netmon-cli"

install -m 0644 "$SCRIPT_DIR/netmon-daemon.service" "$DESK_DIR/usr/lib/systemd/system/netmon-daemon.service"
install -m 0644 "$SCRIPT_DIR/networkmonitor.desktop" "$DESK_DIR/usr/share/applications/networkmonitor.desktop"
install -m 0644 "$SCRIPT_DIR/io.networkmonitor.Desktop.metainfo.xml" "$DESK_DIR/usr/share/metainfo/io.networkmonitor.Desktop.metainfo.xml"
install -m 0644 "$ASSETS_DIR/networkmonitor.svg" "$DESK_DIR/usr/share/icons/hicolor/scalable/apps/networkmonitor.svg"

for sz in 16 32 48 64 128 256 512; do
  mkdir -p "$DESK_DIR/usr/share/icons/hicolor/${sz}x${sz}/apps"
  install -m 0644 \
    "$ASSETS_DIR/icons/hicolor/${sz}x${sz}/apps/networkmonitor.png" \
    "$DESK_DIR/usr/share/icons/hicolor/${sz}x${sz}/apps/networkmonitor.png"
done

DESK_SIZE_KB="$(du -sk --exclude=DEBIAN "$DESK_DIR" | awk '{print $1}')"

cat > "$DESK_DIR/DEBIAN/control" <<EOF
Package: networkmonitor-desktop
Version: ${VERSION}
Section: net
Priority: optional
Architecture: ${DEB_ARCH}
Installed-Size: ${DESK_SIZE_KB}
Maintainer: NetworkMonitor Maintainers <maintainers@networkmonitor.local>
Depends: libc6 (>= 2.34), libgcc-s1, libgtk-3-0 | libgtk-3-0t64, libx11-6, libxcb1, libxkbcommon0, libxkbcommon-x11-0, libwayland-client0, libgl1, libdbus-1-3, libfontconfig1, ca-certificates
Recommends: libayatana-appindicator3-1 | libappindicator3-1, nftables
Conflicts: networkmonitor-cli
Replaces: networkmonitor-cli
Homepage: https://github.com/networkmonitor/networkmonitor
Description: NetworkMonitor DNS lock desktop client, daemon, and CLI
 Provides the native desktop UI (netmon-ui), background DNS lock firewall
 daemon (netmon-daemon), and headless CLI (netmon-cli).
EOF

cat > "$DESK_DIR/DEBIAN/postinst" <<'EOF'
#!/bin/sh
set -e
mkdir -p /etc/netmon
chmod 0700 /etc/netmon || true
if [ -d /run/systemd/system ] && command -v systemctl >/dev/null 2>&1; then
  systemctl daemon-reload || true
fi
if command -v update-desktop-database >/dev/null 2>&1; then
  update-desktop-database -q /usr/share/applications || true
fi
if command -v gtk-update-icon-cache >/dev/null 2>&1; then
  gtk-update-icon-cache -q -t -f /usr/share/icons/hicolor || true
fi
exit 0
EOF

cat > "$DESK_DIR/DEBIAN/prerm" <<'EOF'
#!/bin/sh
set -e
if [ "$1" = "remove" ] && [ -d /run/systemd/system ] && command -v systemctl >/dev/null 2>&1; then
  systemctl stop netmon-daemon.service >/dev/null 2>&1 || true
  systemctl disable netmon-daemon.service >/dev/null 2>&1 || true
fi
exit 0
EOF

cat > "$DESK_DIR/DEBIAN/postrm" <<'EOF'
#!/bin/sh
set -e
if [ -d /run/systemd/system ] && command -v systemctl >/dev/null 2>&1; then
  systemctl daemon-reload || true
fi
if command -v update-desktop-database >/dev/null 2>&1; then
  update-desktop-database -q /usr/share/applications || true
fi
if command -v gtk-update-icon-cache >/dev/null 2>&1; then
  gtk-update-icon-cache -q -t -f /usr/share/icons/hicolor || true
fi
exit 0
EOF

chmod 0755 "$DESK_DIR/DEBIAN/postinst" "$DESK_DIR/DEBIAN/prerm" "$DESK_DIR/DEBIAN/postrm"

find "$DESK_DIR" -type d ! -path "$DESK_DIR/etc/netmon" -exec chmod 0755 {} +
chmod 0700 "$DESK_DIR/etc/netmon"
DESK_DEB="$OUT_DIR/desktop/networkmonitor-desktop_${VERSION}_${DEB_ARCH}.deb"
dpkg-deb --root-owner-group --build "$DESK_DIR" "$DESK_DEB"
echo "Built $DESK_DEB"

# ---------------------------------------------------------------------------
# 2. Headless CLI package: networkmonitor-cli_<ver>_<deb_arch>.deb (ZERO GUI deps)
# ---------------------------------------------------------------------------
CLI_DIR="$STAGE_ROOT/cli"
mkdir -p \
  "$CLI_DIR/DEBIAN" \
  "$CLI_DIR/usr/bin" \
  "$CLI_DIR/usr/lib/systemd/system" \
  "$CLI_DIR/etc/netmon"

chmod 0700 "$CLI_DIR/etc/netmon"

install -m 0755 "$BIN_DIR/netmon-cli" "$CLI_DIR/usr/bin/netmon-cli"
install -m 0755 "$BIN_DIR/netmon-daemon" "$CLI_DIR/usr/bin/netmon-daemon"
install -m 0644 "$SCRIPT_DIR/netmon-daemon.service" "$CLI_DIR/usr/lib/systemd/system/netmon-daemon.service"

CLI_SIZE_KB="$(du -sk --exclude=DEBIAN "$CLI_DIR" | awk '{print $1}')"

cat > "$CLI_DIR/DEBIAN/control" <<EOF
Package: networkmonitor-cli
Version: ${VERSION}
Section: net
Priority: optional
Architecture: ${DEB_ARCH}
Installed-Size: ${CLI_SIZE_KB}
Maintainer: NetworkMonitor Maintainers <maintainers@networkmonitor.local>
Depends: libc6 (>= 2.34), libgcc-s1, ca-certificates
Recommends: nftables
Conflicts: networkmonitor-desktop
Replaces: networkmonitor-desktop
Homepage: https://github.com/networkmonitor/networkmonitor
Description: NetworkMonitor headless server CLI and DNS lock daemon
 Lightweight headless package for servers, VMs, and containers with zero GUI
 dependencies. Provides netmon-cli and netmon-daemon with systemd integration.
EOF

cat > "$CLI_DIR/DEBIAN/postinst" <<'EOF'
#!/bin/sh
set -e
mkdir -p /etc/netmon
chmod 0700 /etc/netmon || true
if [ -d /run/systemd/system ] && command -v systemctl >/dev/null 2>&1; then
  systemctl daemon-reload || true
fi
exit 0
EOF

cat > "$CLI_DIR/DEBIAN/prerm" <<'EOF'
#!/bin/sh
set -e
if [ "$1" = "remove" ] && [ -d /run/systemd/system ] && command -v systemctl >/dev/null 2>&1; then
  systemctl stop netmon-daemon.service >/dev/null 2>&1 || true
  systemctl disable netmon-daemon.service >/dev/null 2>&1 || true
fi
exit 0
EOF

cat > "$CLI_DIR/DEBIAN/postrm" <<'EOF'
#!/bin/sh
set -e
if [ -d /run/systemd/system ] && command -v systemctl >/dev/null 2>&1; then
  systemctl daemon-reload || true
fi
exit 0
EOF

chmod 0755 "$CLI_DIR/DEBIAN/postinst" "$CLI_DIR/DEBIAN/prerm" "$CLI_DIR/DEBIAN/postrm"

find "$CLI_DIR" -type d ! -path "$CLI_DIR/etc/netmon" -exec chmod 0755 {} +
chmod 0700 "$CLI_DIR/etc/netmon"
CLI_DEB="$OUT_DIR/cli/networkmonitor-cli_${VERSION}_${DEB_ARCH}.deb"
dpkg-deb --root-owner-group --build "$CLI_DIR" "$CLI_DEB"
echo "Built $CLI_DEB"
