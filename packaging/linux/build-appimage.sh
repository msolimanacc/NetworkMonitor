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
ARCH="${4:-$(uname -m)}"
RUNTIME="${APPIMAGE_RUNTIME:-/usr/local/share/appimage/runtime-${ARCH}}"

for bin in netmon-ui netmon-daemon netmon-cli; do
  if [[ ! -f "$BIN_DIR/$bin" ]]; then
    echo "ERROR: missing binary: $BIN_DIR/$bin" >&2
    exit 1
  fi
done

if [[ ! -x "$RUNTIME" ]]; then
  echo "ERROR: AppImage runtime not found or not executable: $RUNTIME" >&2
  exit 1
fi
if ! command -v mksquashfs >/dev/null 2>&1; then
  echo "ERROR: mksquashfs not found (install squashfs-tools or run inside netmon-packager)" >&2
  exit 1
fi

WORK="$(mktemp -d)"
trap 'rm -rf "$WORK"' EXIT

APPDIR="$WORK/NetworkMonitor.AppDir"
mkdir -p \
  "$APPDIR/usr/bin" \
  "$APPDIR/usr/lib" \
  "$APPDIR/usr/share/applications" \
  "$APPDIR/usr/share/metainfo" \
  "$APPDIR/usr/share/icons/hicolor/scalable/apps" \
  "$OUT_DIR/desktop"

install -m 0755 "$BIN_DIR/netmon-ui" "$APPDIR/usr/bin/netmon-ui"
install -m 0755 "$BIN_DIR/netmon-daemon" "$APPDIR/usr/bin/netmon-daemon"
install -m 0755 "$BIN_DIR/netmon-cli" "$APPDIR/usr/bin/netmon-cli"

# AppImage desktop entry uses Exec=netmon-ui (no hardcoded /usr/bin prefix)
sed -e 's|^Exec=.*|Exec=netmon-ui|' -e 's|^TryExec=.*|TryExec=netmon-ui|' \
  "$SCRIPT_DIR/networkmonitor.desktop" > "$APPDIR/networkmonitor.desktop"
cp -f "$APPDIR/networkmonitor.desktop" "$APPDIR/usr/share/applications/networkmonitor.desktop"

install -m 0644 "$SCRIPT_DIR/io.networkmonitor.Desktop.metainfo.xml" \
  "$APPDIR/usr/share/metainfo/io.networkmonitor.Desktop.metainfo.xml"
install -m 0644 "$ASSETS_DIR/networkmonitor.svg" \
  "$APPDIR/usr/share/icons/hicolor/scalable/apps/networkmonitor.svg"
install -m 0644 "$ASSETS_DIR/icons/hicolor/256x256/apps/networkmonitor.png" \
  "$APPDIR/networkmonitor.png"
ln -sf "networkmonitor.png" "$APPDIR/.DirIcon"

for sz in 16 32 48 64 128 256 512; do
  mkdir -p "$APPDIR/usr/share/icons/hicolor/${sz}x${sz}/apps"
  install -m 0644 \
    "$ASSETS_DIR/icons/hicolor/${sz}x${sz}/apps/networkmonitor.png" \
    "$APPDIR/usr/share/icons/hicolor/${sz}x${sz}/apps/networkmonitor.png"
done

# Bundle non-core shared libraries via ldd while excluding glibc, GPU drivers,
# X11/Wayland/GTK/GLib/Pango/Cairo/Fontconfig stacks so the AppImage works with
# each target distribution's native graphics and desktop stack.
should_exclude_lib() {
  local base="$1"
  case "$base" in
    linux-vdso*|linux-gate*|ld-linux*|libc.so*|libm.so*|libpthread.so*|librt.so*|libdl.so*|libresolv.so*|libnss*|libnsl*|libutil.so*|libcrypt.so*|libanl.so*)
      return 0 ;;
    libgcc_s.so*|libstdc++.so*)
      return 0 ;;
    libGL*.so*|libEGL*.so*|libGLES*.so*|libdrm*.so*|libgbm*.so*|libvulkan*.so*|libnvidia*.so*|libcuda*.so*)
      return 0 ;;
    libX11*.so*|libXext*.so*|libXrender*.so*|libXcursor*.so*|libXrandr*.so*|libXi*.so*|libXfixes*.so*|libXcomposite*.so*|libXdamage*.so*|libXinerama*.so*|libXau*.so*|libXdmcp*.so*|libXxf86*.so*|libxshmfence*.so*)
      return 0 ;;
    libxcb*.so*|libxkbcommon*.so*|libwayland*.so*)
      return 0 ;;
    libdbus-*.so*|libsystemd*.so*)
      return 0 ;;
    libgtk-3*.so*|libgdk-3*.so*|libgdk_pixbuf*.so*|libglib-*.so*|libgobject-*.so*|libgio-*.so*|libgmodule-*.so*|libgthread-*.so*|libatk*.so*|libepoxy*.so*)
      return 0 ;;
    libpango*.so*|libcairo*.so*|libharfbuzz*.so*|libfontconfig*.so*|libfreetype*.so*|libfribidi*.so*|libpixman*.so*|libgraphite2*.so*)
      return 0 ;;
    libz.so*|libbz2.so*|liblzma.so*|libzstd.so*|libexpat.so*|libpcre*.so*|libffi.so*|libuuid.so*|libblkid.so*|libmount.so*|libselinux.so*)
      return 0 ;;
    *)
      return 1 ;;
  esac
}

bundled_count=0
copy_deps_for() {
  local target="$1"
  local line libpath libbase
  while IFS= read -r line; do
    libpath="$(awk '{for(i=1;i<=NF;i++) if($i=="=>") print $(i+1)}' <<< "$line")"
    [[ -n "$libpath" && -f "$libpath" ]] || continue
    libbase="$(basename "$libpath")"
    if should_exclude_lib "$libbase"; then
      continue
    fi
    if [[ ! -f "$APPDIR/usr/lib/$libbase" ]]; then
      cp -L "$libpath" "$APPDIR/usr/lib/$libbase"
      chmod 0755 "$APPDIR/usr/lib/$libbase" || true
      bundled_count=$((bundled_count + 1))
    fi
  done < <(ldd "$target" 2>/dev/null || true)
}

for bin in netmon-ui netmon-daemon netmon-cli; do
  copy_deps_for "$APPDIR/usr/bin/$bin"
done

# One extra pass for transitive dependencies of bundled libraries
if [[ "$bundled_count" -gt 0 ]]; then
  for so in "$APPDIR/usr/lib/"*.so*; do
    [[ -f "$so" ]] && copy_deps_for "$so"
  done
  if command -v patchelf >/dev/null 2>&1; then
    for bin in "$APPDIR/usr/bin/"*; do
      patchelf --set-rpath '$ORIGIN/../lib' "$bin" || true
    done
    for so in "$APPDIR/usr/lib/"*.so*; do
      [[ -f "$so" ]] && patchelf --set-rpath '$ORIGIN' "$so" || true
    done
  fi
else
  rmdir "$APPDIR/usr/lib"
fi

cat > "$APPDIR/AppRun" <<'EOF'
#!/bin/sh
set -eu
HERE="$(dirname "$(readlink -f "$0")")"
export PATH="${HERE}/usr/bin:${PATH}"
if [ -d "${HERE}/usr/lib" ]; then
  if [ -n "${LD_LIBRARY_PATH:-}" ]; then
    export LD_LIBRARY_PATH="${HERE}/usr/lib:${LD_LIBRARY_PATH}"
  else
    export LD_LIBRARY_PATH="${HERE}/usr/lib"
  fi
fi
exec "${HERE}/usr/bin/netmon-ui" "$@"
EOF
chmod 0755 "$APPDIR/AppRun"

SQUASHFS="$WORK/app.squashfs"
mksquashfs "$APPDIR" "$SQUASHFS" -root-owned -noappend -comp gzip -no-progress

OUT_FILE="$OUT_DIR/desktop/NetworkMonitor-${VERSION}-${ARCH}.AppImage"
cat "$RUNTIME" "$SQUASHFS" > "$OUT_FILE"
chmod 0755 "$OUT_FILE"
echo "Built $OUT_FILE (bundled ${bundled_count} non-core shared libs)"
