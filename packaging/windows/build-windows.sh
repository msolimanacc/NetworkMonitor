#!/usr/bin/env bash
set -euo pipefail

# Build Windows x64 artifacts:
#   - standalone .exe binaries
#   - NSIS Setup .exe installers (via makensis)
#   - MSI installers (via wixl -a x64)
#   - portable .zip bundles
#
# Usage:
#   packaging/windows/build-windows.sh [version] [win_bin_dir] [out_dir]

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

VERSION="${1:-$(detect_version)}"
WIN_BIN_DIR="${2:-${REPO_ROOT}/agent-rust/target/x86_64-pc-windows-gnu/release}"
OUT_DIR="${3:-${REPO_ROOT}/dist/windows}"

if [[ -z "${VERSION}" ]]; then
  echo "Error: could not determine package version" >&2
  exit 1
fi

for bin in netmon-ui.exe netmon-daemon.exe netmon-cli.exe; do
  if [[ ! -f "${WIN_BIN_DIR}/${bin}" ]]; then
    echo "Error: required binary not found: ${WIN_BIN_DIR}/${bin}" >&2
    exit 1
  fi
done

if [[ ! -f "${ASSETS_DIR}/networkmonitor.ico" ]]; then
  echo "Error: required icon not found: ${ASSETS_DIR}/networkmonitor.ico" >&2
  exit 1
fi

# Resolve absolute paths so makensis/wixl behave identically from any cwd
WIN_BIN_DIR="$(cd "${WIN_BIN_DIR}" && pwd)"
mkdir -p "${OUT_DIR}/desktop" "${OUT_DIR}/cli"
OUT_DIR="$(cd "${OUT_DIR}" && pwd)"

DESKTOP_OUT="${OUT_DIR}/desktop"
CLI_OUT="${OUT_DIR}/cli"

echo "==> Packaging Windows x64 artifacts (v${VERSION})"
echo "    BIN_DIR: ${WIN_BIN_DIR}"
echo "    OUT_DIR: ${OUT_DIR}"

# 1. Copy standalone binaries
cp -f "${WIN_BIN_DIR}/netmon-ui.exe" "${DESKTOP_OUT}/netmon-ui.exe"
cp -f "${WIN_BIN_DIR}/netmon-cli.exe" "${CLI_OUT}/netmon-cli.exe"
cp -f "${WIN_BIN_DIR}/netmon-daemon.exe" "${CLI_OUT}/netmon-daemon.exe"

# 2. Build NSIS installers (.exe)
if command -v makensis >/dev/null 2>&1; then
  echo "==> Building NSIS installers..."
  makensis -V2 \
    -DVERSION="${VERSION}" \
    -DBIN_DIR="${WIN_BIN_DIR}" \
    -DASSETS_DIR="${ASSETS_DIR}" \
    -DSCRIPTS_DIR="${SCRIPT_DIR}" \
    -DOUT_FILE="${DESKTOP_OUT}/NetworkMonitor-Desktop-Setup-${VERSION}-x64.exe" \
    "${SCRIPT_DIR}/installer-desktop.nsi"

  makensis -V2 \
    -DVERSION="${VERSION}" \
    -DBIN_DIR="${WIN_BIN_DIR}" \
    -DASSETS_DIR="${ASSETS_DIR}" \
    -DSCRIPTS_DIR="${SCRIPT_DIR}" \
    -DOUT_FILE="${CLI_OUT}/NetworkMonitor-CLI-Setup-${VERSION}-x64.exe" \
    "${SCRIPT_DIR}/installer-cli.nsi"
else
  echo "Error: makensis is required to build Windows NSIS installers" >&2
  exit 1
fi

# 3. Build MSI installers (.msi) via wixl (msitools)
STAGING_DIR="$(mktemp -d)"
trap 'rm -rf "${STAGING_DIR}"' EXIT

if command -v wixl >/dev/null 2>&1; then
  echo "==> Building MSI installers via wixl..."
  # wixl 0.101 calls g_file_get_child on Source/SourceFile paths, which fails on
  # absolute paths. Stage inputs and invoke wixl with relative paths.
  WIX_STAGE="${STAGING_DIR}/wix"
  mkdir -p "${WIX_STAGE}/bin" "${WIX_STAGE}/assets" "${WIX_STAGE}/scripts"
  cp -f "${WIN_BIN_DIR}/netmon-ui.exe" \
        "${WIN_BIN_DIR}/netmon-daemon.exe" \
        "${WIN_BIN_DIR}/netmon-cli.exe" \
        "${WIX_STAGE}/bin/"
  cp -f "${ASSETS_DIR}/networkmonitor.ico" "${WIX_STAGE}/assets/"
  cp -f "${SCRIPT_DIR}/install-service.ps1" \
        "${SCRIPT_DIR}/uninstall-service.ps1" \
        "${WIX_STAGE}/scripts/"
  cp -f "${SCRIPT_DIR}/desktop.wxs" "${WIX_STAGE}/desktop.wxs"

  # wixl 0.101 does not implement the <Environment> child node. Keep pure WiX v3
  # <Environment> in cli.wxs for Windows candle.exe/light.exe, strip it only in the
  # staged copy for wixl, and inject the equivalent MSI Environment table via msibuild.
  python3 - "${SCRIPT_DIR}/cli.wxs" "${WIX_STAGE}/cli.wxs" <<'PY'
import re, sys
src, dst = sys.argv[1], sys.argv[2]
with open(src, "r", encoding="utf-8") as f:
    xml = f.read()
xml_wixl = re.sub(r"\s*<Environment\b[^>]*/>", "", xml, flags=re.DOTALL)
with open(dst, "w", encoding="utf-8") as f:
    f.write(xml_wixl)
PY

  (
    cd "${WIX_STAGE}"
    wixl -a x64 \
      -D Version="${VERSION}" \
      -D BinDir=bin \
      -D AssetsDir=assets \
      -D ScriptsDir=scripts \
      -o desktop.msi \
      desktop.wxs

    wixl -a x64 \
      -D Version="${VERSION}" \
      -D BinDir=bin \
      -D AssetsDir=assets \
      -D ScriptsDir=scripts \
      -o cli.msi \
      cli.wxs

    if command -v msibuild >/dev/null 2>&1 && command -v msiinfo >/dev/null 2>&1; then
      printf 'Environment\tName\tValue\tComponent_\ns72\tl255\tL255\ts72\nEnvironment\tEnvironment\nPATH\t=-*PATH\t[~];[INSTALLFOLDER]\tCmpCliPath\n' > Environment.idt
      printf 'Action\tCondition\tSequence\ns72\tS255\tI2\nInstallExecuteSequence\tAction\n' > InstallExecuteSequence.idt
      msiinfo export cli.msi InstallExecuteSequence | tr -d '\r' | tail -n +4 >> InstallExecuteSequence.idt
      grep -q '^RemoveEnvironmentStrings' InstallExecuteSequence.idt || printf 'RemoveEnvironmentStrings\t\t3300\n' >> InstallExecuteSequence.idt
      grep -q '^WriteEnvironmentStrings' InstallExecuteSequence.idt || printf 'WriteEnvironmentStrings\t\t5200\n' >> InstallExecuteSequence.idt
      msibuild cli.msi -i Environment.idt
      msibuild cli.msi -i InstallExecuteSequence.idt
    else
      echo "Error: msibuild and msiinfo are required to add the MSI Environment table for PATH" >&2
      exit 1
    fi
  )

  mv -f "${WIX_STAGE}/desktop.msi" "${DESKTOP_OUT}/NetworkMonitor-Desktop-${VERSION}-x64.msi"
  mv -f "${WIX_STAGE}/cli.msi" "${CLI_OUT}/NetworkMonitor-CLI-${VERSION}-x64.msi"
else
  echo "Error: wixl (msitools) is required to build Windows MSI installers" >&2
  exit 1
fi

# 4. Build portable ZIP bundles

echo "==> Building portable ZIP bundles..."

DESKTOP_STAGE="${STAGING_DIR}/NetworkMonitor-Desktop-${VERSION}-windows-x64"
mkdir -p "${DESKTOP_STAGE}"
cp -f "${WIN_BIN_DIR}/netmon-ui.exe" \
      "${WIN_BIN_DIR}/netmon-daemon.exe" \
      "${WIN_BIN_DIR}/netmon-cli.exe" \
      "${SCRIPT_DIR}/install-service.ps1" \
      "${SCRIPT_DIR}/uninstall-service.ps1" \
      "${ASSETS_DIR}/networkmonitor.ico" \
      "${DESKTOP_STAGE}/"
cat > "${DESKTOP_STAGE}/README.txt" <<EOF
NetworkMonitor Desktop ${VERSION} (Windows x64 Portable)
======================================================

Contents:
  netmon-ui.exe           Desktop GUI application (system tray + live feed)
  netmon-daemon.exe       Background DNS lock & Windows Firewall daemon
  netmon-cli.exe          Headless CLI for enrollment and diagnostics
  install-service.ps1     Register NetworkMonitorDaemon service / startup task
  uninstall-service.ps1   Remove service and optionally roll back firewall rules

Quick start:
  1. Launch netmon-ui.exe and sign in to your NetworkMonitor server.
  2. (Optional, Admin PowerShell) Enroll & install daemon:
       .\netmon-cli.exe up --server https://<SERVER> --setup-key-file <KEYFILE>
       .\install-service.ps1
EOF

CLI_STAGE="${STAGING_DIR}/networkmonitor-cli-${VERSION}-windows-x64"
mkdir -p "${CLI_STAGE}"
cp -f "${WIN_BIN_DIR}/netmon-cli.exe" \
      "${WIN_BIN_DIR}/netmon-daemon.exe" \
      "${SCRIPT_DIR}/install-service.ps1" \
      "${SCRIPT_DIR}/uninstall-service.ps1" \
      "${CLI_STAGE}/"
cat > "${CLI_STAGE}/README.txt" <<EOF
NetworkMonitor CLI ${VERSION} (Windows x64 Portable)
===================================================

Contents:
  netmon-cli.exe          Headless CLI for enrollment, status, policy & rollback
  netmon-daemon.exe       Background DNS lock & Windows Firewall daemon
  install-service.ps1     Register NetworkMonitorDaemon service / startup task
  uninstall-service.ps1   Remove service and optionally roll back firewall rules

Quick start (Administrator PowerShell):
  .\netmon-cli.exe up --server https://<SERVER> --setup-key-file <KEYFILE>
  .\install-service.ps1
  .\netmon-cli.exe status

Rollback & uninstall (Administrator PowerShell):
  .\uninstall-service.ps1 -RollbackFirewall
EOF

DESKTOP_ZIP="${DESKTOP_OUT}/NetworkMonitor-Desktop-${VERSION}-windows-x64.zip"
CLI_ZIP="${CLI_OUT}/networkmonitor-cli-${VERSION}-windows-x64.zip"
rm -f "${DESKTOP_ZIP}" "${CLI_ZIP}"

if command -v zip >/dev/null 2>&1; then
  (cd "${STAGING_DIR}" && zip -rq "${DESKTOP_ZIP}" "$(basename "${DESKTOP_STAGE}")")
  (cd "${STAGING_DIR}" && zip -rq "${CLI_ZIP}" "$(basename "${CLI_STAGE}")")
else
  python3 - "${STAGING_DIR}" "${DESKTOP_STAGE}" "${DESKTOP_ZIP}" "${CLI_STAGE}" "${CLI_ZIP}" <<'PY'
import os, sys, zipfile
_, root, d_stage, d_zip, c_stage, c_zip = sys.argv
for stage, out in [(d_stage, d_zip), (c_stage, c_zip)]:
    with zipfile.ZipFile(out, "w", compression=zipfile.ZIP_DEFLATED) as zf:
        for dirpath, _, filenames in os.walk(stage):
            for fn in sorted(filenames):
                full = os.path.join(dirpath, fn)
                zf.write(full, os.path.relpath(full, root))
PY
fi

echo "==> Windows packaging complete:"
ls -lh "${DESKTOP_OUT}" "${CLI_OUT}"
