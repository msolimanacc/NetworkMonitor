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
RPM_ARCH="${4:-$(uname -m)}"
CLI_BIN_DIR="${5:-$BIN_DIR}"

for bin in netmon-ui netmon-daemon netmon-cli; do
  if [[ ! -f "$BIN_DIR/$bin" ]]; then
    echo "ERROR: missing binary: $BIN_DIR/$bin" >&2
    exit 1
  fi
done
for bin in netmon-daemon netmon-cli; do
  if [[ ! -f "$CLI_BIN_DIR/$bin" ]]; then
    echo "ERROR: missing CLI binary: $CLI_BIN_DIR/$bin" >&2
    exit 1
  fi
done

if ! command -v rpmbuild >/dev/null 2>&1; then
  echo "ERROR: rpmbuild not found (run inside netmon-packager container)" >&2
  exit 1
fi

mkdir -p "$OUT_DIR/desktop" "$OUT_DIR/cli"
TOPDIR="$(mktemp -d)"
trap 'rm -rf "$TOPDIR"' EXIT
mkdir -p "$TOPDIR"/{BUILD,BUILDROOT,RPMS,SOURCES,SPECS,SRPMS}

# 1. Desktop RPM
rpmbuild -bb \
  --target "$RPM_ARCH" \
  --define "_topdir $TOPDIR" \
  --define "ver $VERSION" \
  --define "target_arch $RPM_ARCH" \
  --define "bindir $BIN_DIR" \
  --define "assetsdir $ASSETS_DIR" \
  --define "linuxdir $SCRIPT_DIR" \
  "$SCRIPT_DIR/networkmonitor-desktop.spec"

DESK_SRC="$(find "$TOPDIR/RPMS" -type f -name "networkmonitor-desktop-${VERSION}-1.*.rpm" | head -n 1)"
if [[ -z "$DESK_SRC" ]]; then
  echo "ERROR: desktop RPM not produced" >&2
  exit 1
fi
DESK_DST="$OUT_DIR/desktop/networkmonitor-desktop-${VERSION}-1.${RPM_ARCH}.rpm"
cp -f "$DESK_SRC" "$DESK_DST"
echo "Built $DESK_DST"

# 2. Headless CLI RPM
rpmbuild -bb \
  --target "$RPM_ARCH" \
  --define "_topdir $TOPDIR" \
  --define "ver $VERSION" \
  --define "target_arch $RPM_ARCH" \
  --define "bindir $CLI_BIN_DIR" \
  --define "linuxdir $SCRIPT_DIR" \
  "$SCRIPT_DIR/networkmonitor-cli.spec"

CLI_SRC="$(find "$TOPDIR/RPMS" -type f -name "networkmonitor-cli-${VERSION}-1.*.rpm" | head -n 1)"
if [[ -z "$CLI_SRC" ]]; then
  echo "ERROR: CLI RPM not produced" >&2
  exit 1
fi
CLI_DST="$OUT_DIR/cli/networkmonitor-cli-${VERSION}-1.${RPM_ARCH}.rpm"
cp -f "$CLI_SRC" "$CLI_DST"
echo "Built $CLI_DST"
