#!/usr/bin/env bash
set -euo pipefail

# Universal Linux installer for NetworkMonitor (Desktop or headless CLI).
# Auto-detects distro from /etc/os-release and picks the native package format.

MODE=""
VERSION=""
BASE_URL="${NETMON_BASE_URL:-}"
SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
DEFAULT_LOCAL_DIST="$(cd "$SCRIPT_DIR/../.." && pwd)/dist/linux"

usage() {
  cat <<'EOF'
Usage: install.sh [OPTIONS]

Options:
  --cli-only        Install headless CLI + daemon (no GUI dependencies)
  --desktop         Install Desktop UI + daemon + CLI
  --version <ver>   Package version to install (default: auto-detected or 0.1.0)
  --base-url <url>  HTTP/HTTPS base URL hosting release artifacts (optional;
                    uses local dist/linux if present)
  -h, --help        Show this help message
EOF
}

while [[ $# -gt 0 ]]; do
  case "$1" in
    --cli-only) MODE="cli"; shift ;;
    --desktop) MODE="desktop"; shift ;;
    --version) VERSION="$2"; shift 2 ;;
    --base-url) BASE_URL="$2"; shift 2 ;;
    -h|--help) usage; exit 0 ;;
    *) echo "Unknown option: $1" >&2; usage; exit 1 ;;
  esac
done

if [[ -z "$MODE" ]]; then
  if [[ -n "${DISPLAY:-}" || -n "${WAYLAND_DISPLAY:-}" ]]; then
    MODE="desktop"
  else
    MODE="cli"
  fi
fi

if [[ -z "$VERSION" ]]; then
  if [[ -f "$SCRIPT_DIR/../../agent-rust/Cargo.toml" ]]; then
    VERSION="$(grep -m1 '^version = "' "$SCRIPT_DIR/../../agent-rust/Cargo.toml" | cut -d'"' -f2 || true)"
  fi
  VERSION="${VERSION:-0.1.0}"
fi

UNAME_ARCH="$(uname -m)"
case "$UNAME_ARCH" in
  x86_64|amd64) ARCH="x86_64"; DEB_ARCH="amd64" ;;
  aarch64|arm64) ARCH="aarch64"; DEB_ARCH="arm64" ;;
  *) echo "Unsupported architecture: $UNAME_ARCH" >&2; exit 1 ;;
esac

DISTRO_ID="unknown"
DISTRO_LIKE=""
if [[ -f /etc/os-release ]]; then
  # shellcheck disable=SC1091
  . /etc/os-release
  DISTRO_ID="${ID:-unknown}"
  DISTRO_LIKE="${ID_LIKE:-}"
fi

SUDO=""
if [[ "$(id -u)" -ne 0 ]]; then
  if command -v sudo >/dev/null 2>&1; then
    SUDO="sudo"
  else
    echo "Root privileges or sudo required to install." >&2
    exit 1
  fi
fi

WORKDIR="$(mktemp -d)"
trap 'rm -rf "$WORKDIR"' EXIT

fetch_artifact() {
  local rel="$1"
  local dst="$WORKDIR/$(basename "$rel")"
  if [[ -z "$BASE_URL" && -f "$DEFAULT_LOCAL_DIST/$rel" ]]; then
    cp -f "$DEFAULT_LOCAL_DIST/$rel" "$dst"
  else
    local url="${BASE_URL:-https://github.com/networkmonitor/networkmonitor/releases/download/v${VERSION}}"
    echo "Downloading ${url}/$(basename "$rel") ..."
    if command -v curl >/dev/null 2>&1; then
      curl -fSL "${url}/$(basename "$rel")" -o "$dst"
    elif command -v wget >/dev/null 2>&1; then
      wget -qO "$dst" "${url}/$(basename "$rel")"
    else
      echo "ERROR: curl or wget is required to download packages." >&2
      exit 1
    fi
  fi
  echo "$dst"
}

is_match() {
  local tokens="$1"
  [[ " $DISTRO_ID $DISTRO_LIKE " == *" $tokens "* ]]
}

install_deb() {
  local pkg_name
  if [[ "$MODE" == "desktop" ]]; then
    pkg_name="desktop/networkmonitor-desktop_${VERSION}_${DEB_ARCH}.deb"
  else
    pkg_name="cli/networkmonitor-cli_${VERSION}_${DEB_ARCH}.deb"
  fi
  local pkg
  pkg="$(fetch_artifact "$pkg_name")"
  if command -v apt-get >/dev/null 2>&1; then
    $SUDO apt-get install -y "$pkg" || { $SUDO dpkg -i "$pkg" && $SUDO apt-get install -f -y; }
  else
    $SUDO dpkg -i "$pkg"
  fi
}

install_rpm() {
  local pkg_name
  if [[ "$MODE" == "desktop" ]]; then
    pkg_name="desktop/networkmonitor-desktop-${VERSION}-1.${ARCH}.rpm"
  else
    pkg_name="cli/networkmonitor-cli-${VERSION}-1.${ARCH}.rpm"
  fi
  local pkg
  pkg="$(fetch_artifact "$pkg_name")"
  if command -v zypper >/dev/null 2>&1; then
    $SUDO zypper --non-interactive install --allow-unsigned-rpm "$pkg"
  elif command -v dnf >/dev/null 2>&1; then
    $SUDO dnf install -y "$pkg"
  elif command -v yum >/dev/null 2>&1; then
    $SUDO yum install -y "$pkg"
  else
    $SUDO rpm -Uvh "$pkg"
  fi
}

install_generic() {
  if [[ "$MODE" == "desktop" ]]; then
    local appimage
    appimage="$(fetch_artifact "desktop/NetworkMonitor-${VERSION}-${ARCH}.AppImage")"
    $SUDO install -m 0755 "$appimage" /usr/local/bin/NetworkMonitor.AppImage
    echo "Installed /usr/local/bin/NetworkMonitor.AppImage"
  else
    local tar_file
    tar_file="$(fetch_artifact "cli/networkmonitor-cli-${VERSION}-linux-${ARCH}-musl.tar.gz")"
    tar -xzf "$tar_file" -C "$WORKDIR"
    local extracted
    extracted="$(find "$WORKDIR" -maxdepth 1 -type d -name 'networkmonitor-cli-*' | head -n 1)"
    $SUDO "$extracted/install-cli.sh"
  fi
}

echo "Detected distro: id=${DISTRO_ID}, like='${DISTRO_LIKE}', arch=${ARCH}, mode=${MODE}"

if is_match "debian" || is_match "ubuntu" || is_match "linuxmint" || is_match "pop"; then
  install_deb
elif is_match "fedora" || is_match "rhel" || is_match "rocky" || is_match "almalinux" || is_match "centos"; then
  install_rpm
elif is_match "opensuse" || is_match "suse" || is_match "sles"; then
  install_rpm
else
  install_generic
fi

echo "Done! NetworkMonitor (${MODE}) v${VERSION} installed."
