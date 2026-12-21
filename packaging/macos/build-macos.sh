#!/usr/bin/env bash
set -euo pipefail

# Build macOS packaging artifacts:
#   - NetworkMonitor.app bundle
#   - NetworkMonitor-<ver>-macos-<arch>.dmg
#   - NetworkMonitor-Desktop-<ver>-macos-<arch>.pkg
#   - NetworkMonitor-CLI-<ver>-macos-<arch>.pkg
#   - NetworkMonitor-Desktop-<ver>-macos-<arch>.tar.gz
#   - networkmonitor-cli-<ver>-macos-<arch>.tar.gz
#
# Must be executed on macOS (requires lipo, hdiutil, pkgbuild, productbuild).
#
# Usage:
#   packaging/macos/build-macos.sh [--arch arm64|x86_64|universal] [--version <ver>] \
#     [--bin-dir <dir>] [--arm64-bin-dir <dir>] [--x86_64-bin-dir <dir>] [--out-dir <dir>]

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
REPO_ROOT="$(cd "${SCRIPT_DIR}/../.." && pwd)"
ASSETS_DIR="${REPO_ROOT}/packaging/assets"

detect_version() {
  local cargo_toml="${REPO_ROOT}/agent-rust/Cargo.toml"
  if [[ -f "${cargo_toml}" ]]; then
    sed -n 's/^version = "\([^"]*\)"/\1/p' "${cargo_toml}" | head -n1
  else
    echo "0.1.0"
  fi
}

ARCH="universal"
VERSION="$(detect_version)"
BIN_DIR=""
ARM64_BIN_DIR="${REPO_ROOT}/agent-rust/target/aarch64-apple-darwin/release"
X86_64_BIN_DIR="${REPO_ROOT}/agent-rust/target/x86_64-apple-darwin/release"
OUT_DIR="${REPO_ROOT}/dist/macos"
SIGN_IDENTITY="${APPLE_SIGN_IDENTITY:--}"

while [[ $# -gt 0 ]]; do
  case "$1" in
    --arch)
      ARCH="${2:?missing value for --arch}"
      shift 2
      ;;
    --version)
      VERSION="${2:?missing value for --version}"
      shift 2
      ;;
    --bin-dir)
      BIN_DIR="${2:?missing value for --bin-dir}"
      shift 2
      ;;
    --arm64-bin-dir)
      ARM64_BIN_DIR="${2:?missing value for --arm64-bin-dir}"
      shift 2
      ;;
    --x86_64-bin-dir)
      X86_64_BIN_DIR="${2:?missing value for --x86_64-bin-dir}"
      shift 2
      ;;
    --out-dir)
      OUT_DIR="${2:?missing value for --out-dir}"
      shift 2
      ;;
    -h|--help)
      sed -n '2,18p' "$0"
      exit 0
      ;;
    *)
      echo "Error: unknown argument: $1" >&2
      exit 1
      ;;
  esac
done

case "${ARCH}" in
  arm64)
    HOST_ARCHS="arm64"
    SINGLE_BIN_DIR="${BIN_DIR:-${ARM64_BIN_DIR}}"
    ;;
  x86_64)
    HOST_ARCHS="x86_64"
    SINGLE_BIN_DIR="${BIN_DIR:-${X86_64_BIN_DIR}}"
    ;;
  universal)
    HOST_ARCHS="arm64,x86_64"
    ;;
  *)
    echo "Error: --arch must be arm64, x86_64, or universal (got '${ARCH}')" >&2
    exit 1
    ;;
esac

if [[ "$(uname -s)" != "Darwin" ]]; then
  echo "Error: packaging/macos/build-macos.sh must be run on macOS (detected $(uname -s))." >&2
  exit 1
fi

for tool in hdiutil pkgbuild productbuild tar; do
  if ! command -v "${tool}" >/dev/null 2>&1; then
    echo "Error: required macOS tool not found: ${tool}" >&2
    exit 1
  fi
done

if [[ ! -f "${ASSETS_DIR}/networkmonitor.icns" ]]; then
  echo "Error: icon not found: ${ASSETS_DIR}/networkmonitor.icns" >&2
  exit 1
fi

mkdir -p "${OUT_DIR}/desktop" "${OUT_DIR}/cli"
OUT_DIR="$(cd "${OUT_DIR}" && pwd)"
DESKTOP_OUT="${OUT_DIR}/desktop"
CLI_OUT="${OUT_DIR}/cli"

WORK_DIR="$(mktemp -d)"
trap 'rm -rf "${WORK_DIR}"' EXIT

MERGED_BIN="${WORK_DIR}/bin"
mkdir -p "${MERGED_BIN}"

echo "==> Preparing macOS binaries (v${VERSION}, arch=${ARCH})"
for bin in netmon-ui netmon-daemon netmon-cli; do
  if [[ "${ARCH}" == "universal" ]]; then
    if ! command -v lipo >/dev/null 2>&1; then
      echo "Error: lipo is required to build universal binaries" >&2
      exit 1
    fi
    if [[ ! -f "${ARM64_BIN_DIR}/${bin}" || ! -f "${X86_64_BIN_DIR}/${bin}" ]]; then
      echo "Error: missing ${bin} in arm64 (${ARM64_BIN_DIR}) or x86_64 (${X86_64_BIN_DIR})" >&2
      exit 1
    fi
    lipo -create \
      "${ARM64_BIN_DIR}/${bin}" \
      "${X86_64_BIN_DIR}/${bin}" \
      -output "${MERGED_BIN}/${bin}"
  else
    if [[ ! -f "${SINGLE_BIN_DIR}/${bin}" ]]; then
      echo "Error: missing ${SINGLE_BIN_DIR}/${bin}" >&2
      exit 1
    fi
    cp -f "${SINGLE_BIN_DIR}/${bin}" "${MERGED_BIN}/${bin}"
  fi
  chmod 0755 "${MERGED_BIN}/${bin}"
done

# Generate LaunchDaemon plist pointing to /etc/netmon (matches default_cli_config_dir)
PLIST_FILE="${WORK_DIR}/com.networkmonitor.daemon.plist"
cat > "${PLIST_FILE}" <<'PLIST'
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0">
<dict>
    <key>Label</key>
    <string>com.networkmonitor.daemon</string>
    <key>ProgramArguments</key>
    <array>
        <string>/usr/local/bin/netmon-daemon</string>
        <string>--config-dir</string>
        <string>/etc/netmon</string>
        <string>--socket</string>
        <string>/var/run/netmon/daemon.sock</string>
    </array>
    <key>RunAtLoad</key>
    <true/>
    <key>KeepAlive</key>
    <dict>
        <key>SuccessfulExit</key>
        <false/>
    </dict>
    <key>Umask</key>
    <integer>63</integer>
    <key>StandardOutPath</key>
    <string>/var/log/netmon-daemon.log</string>
    <key>StandardErrorPath</key>
    <string>/var/log/netmon-daemon.err.log</string>
    <key>ProcessType</key>
    <string>Background</string>
</dict>
</plist>
PLIST

# 1. Build NetworkMonitor.app bundle
APP_DIR="${WORK_DIR}/NetworkMonitor.app"
mkdir -p "${APP_DIR}/Contents/MacOS" "${APP_DIR}/Contents/Resources"
cp -f "${MERGED_BIN}/netmon-ui" "${MERGED_BIN}/netmon-daemon" "${MERGED_BIN}/netmon-cli" "${APP_DIR}/Contents/MacOS/"
cp -f "${ASSETS_DIR}/networkmonitor.icns" "${APP_DIR}/Contents/Resources/networkmonitor.icns"
cp -f "${PLIST_FILE}" "${APP_DIR}/Contents/Resources/com.networkmonitor.daemon.plist"
cp -f "${SCRIPT_DIR}/setup-pf-anchor.sh" "${APP_DIR}/Contents/Resources/setup-pf-anchor.sh"
chmod 0755 "${APP_DIR}/Contents/Resources/setup-pf-anchor.sh"

sed "s/__VERSION__/${VERSION}/g" "${SCRIPT_DIR}/Info.plist.template" > "${APP_DIR}/Contents/Info.plist"
printf 'APPL????' > "${APP_DIR}/Contents/PkgInfo"

if command -v codesign >/dev/null 2>&1; then
  echo "==> Code-signing NetworkMonitor.app (identity: ${SIGN_IDENTITY})"
  codesign --force --deep --sign "${SIGN_IDENTITY}" "${APP_DIR}"
fi

# 2. Build DMG with /Applications symlink
echo "==> Building DMG..."
DMG_STAGE="${WORK_DIR}/dmg-stage"
mkdir -p "${DMG_STAGE}"
cp -R "${APP_DIR}" "${DMG_STAGE}/NetworkMonitor.app"
ln -s /Applications "${DMG_STAGE}/Applications"
DMG_OUT="${DESKTOP_OUT}/NetworkMonitor-${VERSION}-macos-${ARCH}.dmg"
rm -f "${DMG_OUT}"
hdiutil create \
  -volname "NetworkMonitor ${VERSION}" \
  -srcfolder "${DMG_STAGE}" \
  -ov \
  -format UDZO \
  "${DMG_OUT}"

# 3. Build Desktop .pkg
echo "==> Building Desktop .pkg..."
DESKTOP_PKG_ROOT="${WORK_DIR}/desktop-pkg-root"
DESKTOP_SCRIPTS="${WORK_DIR}/desktop-scripts"
mkdir -p "${DESKTOP_PKG_ROOT}/Applications" "${DESKTOP_SCRIPTS}"
cp -R "${APP_DIR}" "${DESKTOP_PKG_ROOT}/Applications/NetworkMonitor.app"
cp -f "${SCRIPT_DIR}/postinstall-desktop.sh" "${DESKTOP_SCRIPTS}/postinstall"
chmod 0755 "${DESKTOP_SCRIPTS}/postinstall"

DESKTOP_COMP_PKG="${WORK_DIR}/NetworkMonitor-Desktop-component.pkg"
pkgbuild \
  --root "${DESKTOP_PKG_ROOT}" \
  --scripts "${DESKTOP_SCRIPTS}" \
  --identifier "io.networkmonitor.desktop.pkg" \
  --version "${VERSION}" \
  --install-location "/" \
  "${DESKTOP_COMP_PKG}"

sed -e "s/__VERSION__/${VERSION}/g" -e "s/__HOST_ARCHS__/${HOST_ARCHS}/g" \
  "${SCRIPT_DIR}/distribution-desktop.xml" > "${WORK_DIR}/distribution-desktop.xml"

productbuild \
  --distribution "${WORK_DIR}/distribution-desktop.xml" \
  --package-path "${WORK_DIR}" \
  "${DESKTOP_OUT}/NetworkMonitor-Desktop-${VERSION}-macos-${ARCH}.pkg"

# 4. Build CLI .pkg
echo "==> Building CLI .pkg..."
CLI_PKG_ROOT="${WORK_DIR}/cli-pkg-root"
CLI_SCRIPTS="${WORK_DIR}/cli-scripts"
mkdir -p \
  "${CLI_PKG_ROOT}/usr/local/bin" \
  "${CLI_PKG_ROOT}/usr/local/share/networkmonitor" \
  "${CLI_PKG_ROOT}/Library/LaunchDaemons" \
  "${CLI_SCRIPTS}"

cp -f "${MERGED_BIN}/netmon-cli" "${MERGED_BIN}/netmon-daemon" "${CLI_PKG_ROOT}/usr/local/bin/"
cp -f "${SCRIPT_DIR}/setup-pf-anchor.sh" "${CLI_PKG_ROOT}/usr/local/share/networkmonitor/setup-pf-anchor.sh"
chmod 0755 "${CLI_PKG_ROOT}/usr/local/share/networkmonitor/setup-pf-anchor.sh"
cp -f "${PLIST_FILE}" "${CLI_PKG_ROOT}/Library/LaunchDaemons/com.networkmonitor.daemon.plist"
cp -f "${SCRIPT_DIR}/postinstall-cli.sh" "${CLI_SCRIPTS}/postinstall"
chmod 0755 "${CLI_SCRIPTS}/postinstall"

CLI_COMP_PKG="${WORK_DIR}/NetworkMonitor-CLI-component.pkg"
pkgbuild \
  --root "${CLI_PKG_ROOT}" \
  --scripts "${CLI_SCRIPTS}" \
  --identifier "io.networkmonitor.cli.pkg" \
  --version "${VERSION}" \
  --install-location "/" \
  "${CLI_COMP_PKG}"

sed -e "s/__VERSION__/${VERSION}/g" -e "s/__HOST_ARCHS__/${HOST_ARCHS}/g" \
  "${SCRIPT_DIR}/distribution-cli.xml" > "${WORK_DIR}/distribution-cli.xml"

productbuild \
  --distribution "${WORK_DIR}/distribution-cli.xml" \
  --package-path "${WORK_DIR}" \
  "${CLI_OUT}/NetworkMonitor-CLI-${VERSION}-macos-${ARCH}.pkg"

# 5. Build .tar.gz archives
echo "==> Building tar.gz archives..."
DESKTOP_TAR_STAGE="${WORK_DIR}/NetworkMonitor-Desktop-${VERSION}-macos-${ARCH}"
mkdir -p "${DESKTOP_TAR_STAGE}"
cp -R "${APP_DIR}" "${DESKTOP_TAR_STAGE}/NetworkMonitor.app"
cp -f "${SCRIPT_DIR}/setup-pf-anchor.sh" "${DESKTOP_TAR_STAGE}/setup-pf-anchor.sh"
cp -f "${PLIST_FILE}" "${DESKTOP_TAR_STAGE}/com.networkmonitor.daemon.plist"
tar -C "${WORK_DIR}" -czf \
  "${DESKTOP_OUT}/NetworkMonitor-Desktop-${VERSION}-macos-${ARCH}.tar.gz" \
  "$(basename "${DESKTOP_TAR_STAGE}")"

CLI_TAR_STAGE="${WORK_DIR}/networkmonitor-cli-${VERSION}-macos-${ARCH}"
mkdir -p "${CLI_TAR_STAGE}"
cp -f "${MERGED_BIN}/netmon-cli" "${MERGED_BIN}/netmon-daemon" "${CLI_TAR_STAGE}/"
cp -f "${SCRIPT_DIR}/setup-pf-anchor.sh" "${CLI_TAR_STAGE}/setup-pf-anchor.sh"
cp -f "${PLIST_FILE}" "${CLI_TAR_STAGE}/com.networkmonitor.daemon.plist"
tar -C "${WORK_DIR}" -czf \
  "${CLI_OUT}/networkmonitor-cli-${VERSION}-macos-${ARCH}.tar.gz" \
  "$(basename "${CLI_TAR_STAGE}")"

echo "==> macOS packaging complete:"
ls -lh "${DESKTOP_OUT}" "${CLI_OUT}"
