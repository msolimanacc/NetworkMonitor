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
GLIBC_BIN_DIR="${2:-$REPO_ROOT/agent-rust/target/release}"
MUSL_BIN_DIR="${3:-$REPO_ROOT/agent-rust/target/x86_64-unknown-linux-musl/release}"
OUT_DIR="${4:-$REPO_ROOT/dist/linux}"
ARCH="${5:-$(uname -m)}"

for bin in netmon-ui netmon-daemon netmon-cli; do
  if [[ ! -f "$GLIBC_BIN_DIR/$bin" ]]; then
    echo "ERROR: missing desktop binary: $GLIBC_BIN_DIR/$bin" >&2
    exit 1
  fi
done
for bin in netmon-cli netmon-daemon; do
  if [[ ! -f "$MUSL_BIN_DIR/$bin" ]]; then
    echo "ERROR: missing musl CLI binary: $MUSL_BIN_DIR/$bin" >&2
    exit 1
  fi
done

mkdir -p "$OUT_DIR/desktop" "$OUT_DIR/cli"
STAGE_ROOT="$(mktemp -d)"
trap 'rm -rf "$STAGE_ROOT"' EXIT

# ---------------------------------------------------------------------------
# 1. Desktop tarball: networkmonitor-desktop-<ver>-linux-<arch>.tar.gz
# ---------------------------------------------------------------------------
DESK_NAME="networkmonitor-desktop-${VERSION}-linux-${ARCH}"
DESK_DIR="$STAGE_ROOT/$DESK_NAME"
mkdir -p \
  "$DESK_DIR/bin" \
  "$DESK_DIR/share/applications" \
  "$DESK_DIR/share/metainfo" \
  "$DESK_DIR/share/icons/hicolor/scalable/apps" \
  "$DESK_DIR/systemd"

install -m 0755 "$GLIBC_BIN_DIR/netmon-ui" "$DESK_DIR/bin/netmon-ui"
install -m 0755 "$GLIBC_BIN_DIR/netmon-daemon" "$DESK_DIR/bin/netmon-daemon"
install -m 0755 "$GLIBC_BIN_DIR/netmon-cli" "$DESK_DIR/bin/netmon-cli"

sed -e 's|^Exec=.*|Exec=/usr/local/bin/netmon-ui|' \
    -e 's|^TryExec=.*|TryExec=/usr/local/bin/netmon-ui|' \
    "$SCRIPT_DIR/networkmonitor.desktop" > "$DESK_DIR/share/applications/networkmonitor.desktop"
install -m 0644 "$SCRIPT_DIR/io.networkmonitor.Desktop.metainfo.xml" \
  "$DESK_DIR/share/metainfo/io.networkmonitor.Desktop.metainfo.xml"
install -m 0644 "$ASSETS_DIR/networkmonitor.svg" \
  "$DESK_DIR/share/icons/hicolor/scalable/apps/networkmonitor.svg"

for sz in 16 32 48 64 128 256 512; do
  mkdir -p "$DESK_DIR/share/icons/hicolor/${sz}x${sz}/apps"
  install -m 0644 \
    "$ASSETS_DIR/icons/hicolor/${sz}x${sz}/apps/networkmonitor.png" \
    "$DESK_DIR/share/icons/hicolor/${sz}x${sz}/apps/networkmonitor.png"
done

sed 's|^ExecStart=/usr/bin/netmon-daemon|ExecStart=/usr/local/bin/netmon-daemon|' \
  "$SCRIPT_DIR/netmon-daemon.service" > "$DESK_DIR/systemd/netmon-daemon.service"

cat > "$DESK_DIR/install.sh" <<'EOF'
#!/usr/bin/env bash
set -euo pipefail
HERE="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
PREFIX="${PREFIX:-/usr/local}"
if [[ "$(id -u)" -ne 0 ]]; then
  echo "Please run as root (e.g. sudo ./install.sh)" >&2
  exit 1
fi
install -d "$PREFIX/bin" "$PREFIX/share/applications" "$PREFIX/share/metainfo" "$PREFIX/share/icons/hicolor" /etc/netmon
chmod 0700 /etc/netmon
install -m 0755 "$HERE/bin/netmon-ui" "$PREFIX/bin/netmon-ui"
install -m 0755 "$HERE/bin/netmon-daemon" "$PREFIX/bin/netmon-daemon"
install -m 0755 "$HERE/bin/netmon-cli" "$PREFIX/bin/netmon-cli"
install -m 0644 "$HERE/share/applications/networkmonitor.desktop" "$PREFIX/share/applications/networkmonitor.desktop"
install -m 0644 "$HERE/share/metainfo/io.networkmonitor.Desktop.metainfo.xml" "$PREFIX/share/metainfo/io.networkmonitor.Desktop.metainfo.xml"
cp -r "$HERE/share/icons/hicolor/." "$PREFIX/share/icons/hicolor/"
if [[ -d /etc/systemd/system ]]; then
  sed "s|^ExecStart=.*netmon-daemon|ExecStart=${PREFIX}/bin/netmon-daemon|" \
    "$HERE/systemd/netmon-daemon.service" > /etc/systemd/system/netmon-daemon.service
  chmod 0644 /etc/systemd/system/netmon-daemon.service
  if command -v systemctl >/dev/null 2>&1 && [[ -d /run/systemd/system ]]; then
    systemctl daemon-reload || true
  fi
fi
command -v update-desktop-database >/dev/null 2>&1 && update-desktop-database -q "$PREFIX/share/applications" || true
command -v gtk-update-icon-cache >/dev/null 2>&1 && gtk-update-icon-cache -q -t -f "$PREFIX/share/icons/hicolor" || true
echo "NetworkMonitor Desktop installed to $PREFIX"
EOF

cat > "$DESK_DIR/uninstall.sh" <<'EOF'
#!/usr/bin/env bash
set -euo pipefail
PREFIX="${PREFIX:-/usr/local}"
if [[ "$(id -u)" -ne 0 ]]; then
  echo "Please run as root (e.g. sudo ./uninstall.sh)" >&2
  exit 1
fi
if command -v systemctl >/dev/null 2>&1 && [[ -d /run/systemd/system ]]; then
  systemctl stop netmon-daemon.service >/dev/null 2>&1 || true
  systemctl disable netmon-daemon.service >/dev/null 2>&1 || true
fi
rm -f /etc/systemd/system/netmon-daemon.service
rm -f "$PREFIX/bin/netmon-ui" "$PREFIX/bin/netmon-daemon" "$PREFIX/bin/netmon-cli"
rm -f "$PREFIX/share/applications/networkmonitor.desktop"
rm -f "$PREFIX/share/metainfo/io.networkmonitor.Desktop.metainfo.xml"
rm -f "$PREFIX/share/icons/hicolor/scalable/apps/networkmonitor.svg"
for sz in 16 32 48 64 128 256 512; do
  rm -f "$PREFIX/share/icons/hicolor/${sz}x${sz}/apps/networkmonitor.png"
done
if command -v systemctl >/dev/null 2>&1 && [[ -d /run/systemd/system ]]; then
  systemctl daemon-reload || true
fi
command -v update-desktop-database >/dev/null 2>&1 && update-desktop-database -q "$PREFIX/share/applications" || true
command -v gtk-update-icon-cache >/dev/null 2>&1 && gtk-update-icon-cache -q -t -f "$PREFIX/share/icons/hicolor" || true
echo "NetworkMonitor Desktop removed from $PREFIX (config in /etc/netmon preserved)."
EOF

chmod 0755 "$DESK_DIR/install.sh" "$DESK_DIR/uninstall.sh"

cat > "$DESK_DIR/README.txt" <<EOF
NetworkMonitor Desktop ${VERSION} (Linux ${ARCH})
================================================

Contents:
  bin/netmon-ui, bin/netmon-daemon, bin/netmon-cli
  share/applications/networkmonitor.desktop
  share/metainfo/io.networkmonitor.Desktop.metainfo.xml
  share/icons/hicolor/...
  systemd/netmon-daemon.service (configured for /usr/local/bin/netmon-daemon)

Install:
  sudo ./install.sh

Uninstall:
  sudo ./uninstall.sh

Enroll & enable daemon (optional):
  sudo netmon-cli up --server https://<your-server> --setup-key-file /path/to/key
  sudo systemctl enable --now netmon-daemon.service
EOF

DESK_TAR="$OUT_DIR/desktop/${DESK_NAME}.tar.gz"
tar -C "$STAGE_ROOT" --owner=0 --group=0 -czf "$DESK_TAR" "$DESK_NAME"
echo "Built $DESK_TAR"

# ---------------------------------------------------------------------------
# 2. Static musl CLI tarball: networkmonitor-cli-<ver>-linux-<arch>-musl.tar.gz
# ---------------------------------------------------------------------------
CLI_NAME="networkmonitor-cli-${VERSION}-linux-${ARCH}-musl"
CLI_DIR="$STAGE_ROOT/$CLI_NAME"
mkdir -p "$CLI_DIR/bin" "$CLI_DIR/systemd"

install -m 0755 "$MUSL_BIN_DIR/netmon-cli" "$CLI_DIR/bin/netmon-cli"
install -m 0755 "$MUSL_BIN_DIR/netmon-daemon" "$CLI_DIR/bin/netmon-daemon"
sed 's|^ExecStart=/usr/bin/netmon-daemon|ExecStart=/usr/local/bin/netmon-daemon|' \
  "$SCRIPT_DIR/netmon-daemon.service" > "$CLI_DIR/systemd/netmon-daemon.service"

cat > "$CLI_DIR/install-cli.sh" <<'EOF'
#!/usr/bin/env bash
set -euo pipefail
HERE="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
PREFIX="${PREFIX:-/usr/local}"
if [[ "$(id -u)" -ne 0 ]]; then
  echo "Please run as root (e.g. sudo ./install-cli.sh)" >&2
  exit 1
fi
install -d "$PREFIX/bin" /etc/netmon
chmod 0700 /etc/netmon
install -m 0755 "$HERE/bin/netmon-cli" "$PREFIX/bin/netmon-cli"
install -m 0755 "$HERE/bin/netmon-daemon" "$PREFIX/bin/netmon-daemon"
if [[ -d /etc/systemd/system ]]; then
  sed "s|^ExecStart=.*netmon-daemon|ExecStart=${PREFIX}/bin/netmon-daemon|" \
    "$HERE/systemd/netmon-daemon.service" > /etc/systemd/system/netmon-daemon.service
  chmod 0644 /etc/systemd/system/netmon-daemon.service
  if command -v systemctl >/dev/null 2>&1 && [[ -d /run/systemd/system ]]; then
    systemctl daemon-reload || true
  fi
fi
echo "NetworkMonitor CLI (static musl) installed to $PREFIX"
EOF

cat > "$CLI_DIR/uninstall-cli.sh" <<'EOF'
#!/usr/bin/env bash
set -euo pipefail
PREFIX="${PREFIX:-/usr/local}"
if [[ "$(id -u)" -ne 0 ]]; then
  echo "Please run as root (e.g. sudo ./uninstall-cli.sh)" >&2
  exit 1
fi
if command -v systemctl >/dev/null 2>&1 && [[ -d /run/systemd/system ]]; then
  systemctl stop netmon-daemon.service >/dev/null 2>&1 || true
  systemctl disable netmon-daemon.service >/dev/null 2>&1 || true
fi
rm -f /etc/systemd/system/netmon-daemon.service
rm -f "$PREFIX/bin/netmon-cli" "$PREFIX/bin/netmon-daemon"
if command -v systemctl >/dev/null 2>&1 && [[ -d /run/systemd/system ]]; then
  systemctl daemon-reload || true
fi
echo "NetworkMonitor CLI removed from $PREFIX (config in /etc/netmon preserved)."
EOF

chmod 0755 "$CLI_DIR/install-cli.sh" "$CLI_DIR/uninstall-cli.sh"

cat > "$CLI_DIR/README.txt" <<EOF
NetworkMonitor CLI ${VERSION} (Linux ${ARCH}, static musl)
=========================================================

Zero dynamic library dependencies. Works on Alpine, Arch, Debian, Ubuntu,
Fedora, RHEL/Rocky/Alma, Proxmox VE/LXC, and minimal container images.

Install:
  sudo ./install-cli.sh

Enroll & start daemon:
  sudo netmon-cli up --server https://<your-server> --setup-key-file /path/to/key
  sudo systemctl enable --now netmon-daemon.service

Uninstall:
  sudo ./uninstall-cli.sh
EOF

CLI_TAR="$OUT_DIR/cli/${CLI_NAME}.tar.gz"
tar -C "$STAGE_ROOT" --owner=0 --group=0 -czf "$CLI_TAR" "$CLI_NAME"
echo "Built $CLI_TAR"
