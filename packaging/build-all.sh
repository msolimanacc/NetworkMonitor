#!/usr/bin/env bash
set -euo pipefail

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
REPO_ROOT="$(cd "$SCRIPT_DIR/.." && pwd)"
IMAGE_NAME="${NETMON_PACKAGER_IMAGE:-netmon-packager}"
CARGO_CACHE_VOLUME="${NETMON_CARGO_CACHE:-netmon_cargo_cache}"

NO_DOCKER_BUILD=0
SKIP_WINDOWS=0
VERSION=""

usage() {
  cat <<'EOF'
Usage: packaging/build-all.sh [OPTIONS]

Options:
  --no-docker-build   Skip building the netmon-packager Docker image
  --skip-windows      Skip Windows cross-compilation and installer packaging
  --version <ver>     Override version from agent-rust/Cargo.toml
  -h, --help          Show this help message
EOF
}

while [[ $# -gt 0 ]]; do
  case "$1" in
    --no-docker-build) NO_DOCKER_BUILD=1; shift ;;
    --skip-windows) SKIP_WINDOWS=1; shift ;;
    --version) VERSION="$2"; shift 2 ;;
    -h|--help) usage; exit 0 ;;
    *) echo "Unknown option: $1" >&2; usage; exit 1 ;;
  esac
done

if [[ -z "$VERSION" ]]; then
  VERSION="$(python3 - "$REPO_ROOT/agent-rust/Cargo.toml" <<'PY'
import re, sys
text = open(sys.argv[1], "r", encoding="utf-8").read()
m = re.search(r'^\[workspace\.package\][^\[]*?^version\s*=\s*"([^"]+)"', text, re.M | re.S)
if not m:
    raise SystemExit("Could not find workspace.package.version in agent-rust/Cargo.toml")
print(m.group(1))
PY
)"
fi

echo "==> NetworkMonitor packager build-all (version=${VERSION})"

# Ensure icons/assets exist on host before entering container
if [[ ! -f "$REPO_ROOT/packaging/assets/networkmonitor.ico" || ! -f "$REPO_ROOT/packaging/assets/networkmonitor.icns" ]]; then
  echo "==> Generating icons..."
  python3 "$REPO_ROOT/packaging/scripts/generate-icons.py"
fi

if [[ "$NO_DOCKER_BUILD" -eq 0 ]]; then
  echo "==> Building Docker image: $IMAGE_NAME"
  docker build -f "$REPO_ROOT/packaging/Dockerfile.packager" -t "$IMAGE_NAME" "$REPO_ROOT/packaging"
fi

HOST_UID="$(id -u)"
HOST_GID="$(id -g)"

docker run --rm \
  -v "$REPO_ROOT:/work" \
  -v "${CARGO_CACHE_VOLUME}:/usr/local/cargo/registry" \
  -e CARGO_TARGET_DIR=/tmp/cargo-target \
  -e HOST_UID="$HOST_UID" \
  -e HOST_GID="$HOST_GID" \
  -e VERSION="$VERSION" \
  -e SKIP_WINDOWS="$SKIP_WINDOWS" \
  "$IMAGE_NAME" \
  bash -euo pipefail -c '
    DIST_DIR="/work/dist"
    cleanup_perms() {
      if [ -d "$DIST_DIR" ]; then
        chown -R "${HOST_UID}:${HOST_GID}" "$DIST_DIR" || true
      fi
    }
    trap cleanup_perms EXIT

    mkdir -p "$DIST_DIR"
    find "$DIST_DIR" -mindepth 1 -maxdepth 1 -exec rm -rf {} +

    echo "==> Running cargo test --workspace"
    cargo test --manifest-path /work/agent-rust/Cargo.toml --workspace

    echo "==> Running cargo clippy --workspace --all-targets -- -D warnings"
    cargo clippy --manifest-path /work/agent-rust/Cargo.toml --workspace --all-targets -- -D warnings

    echo "==> Building Linux glibc release binaries (x86_64)"
    cargo build --manifest-path /work/agent-rust/Cargo.toml --workspace --release

    echo "==> Building Linux static musl CLI/daemon binaries (x86_64-unknown-linux-musl)"
    cargo build --manifest-path /work/agent-rust/Cargo.toml --release \
      --target x86_64-unknown-linux-musl -p netmon-cli -p netmon-daemon

    GLIBC_BIN="/tmp/cargo-target/release"
    MUSL_BIN="/tmp/cargo-target/x86_64-unknown-linux-musl/release"
    WIN_BIN="/tmp/cargo-target/x86_64-pc-windows-gnu/release"

    echo "==> Packaging Linux .deb"
    /work/packaging/linux/build-deb.sh "$VERSION" "$GLIBC_BIN" "$DIST_DIR/linux" amd64

    echo "==> Packaging Linux .rpm"
    /work/packaging/linux/build-rpm.sh "$VERSION" "$GLIBC_BIN" "$DIST_DIR/linux" x86_64

    echo "==> Packaging Linux AppImage"
    /work/packaging/linux/build-appimage.sh "$VERSION" "$GLIBC_BIN" "$DIST_DIR/linux" x86_64

    echo "==> Packaging Linux tarballs (desktop + static musl CLI)"
    /work/packaging/linux/build-tarball.sh "$VERSION" "$GLIBC_BIN" "$MUSL_BIN" "$DIST_DIR/linux" x86_64

    echo "==> Generating APT & RPM repositories"
    /work/packaging/linux/generate-repos.sh "$DIST_DIR/linux"

    if [ "$SKIP_WINDOWS" -eq 0 ]; then
      echo "==> Building Windows x64 binaries (x86_64-pc-windows-gnu)"
      cargo build --manifest-path /work/agent-rust/Cargo.toml --release \
        --target x86_64-pc-windows-gnu -p netmon-cli -p netmon-daemon -p netmon-ui

      echo "==> Packaging Windows installers (.exe, .msi, .zip)"
      if [ -x /work/packaging/windows/build-windows.sh ]; then
        /work/packaging/windows/build-windows.sh "$VERSION" "$WIN_BIN" "$DIST_DIR/windows"
      else
        echo "ERROR: /work/packaging/windows/build-windows.sh not found or not executable" >&2
        exit 1
      fi
    fi

    echo "==> Generating SHA256SUMS.txt"
    (
      cd "$DIST_DIR"
      find . -type f ! -name "SHA256SUMS.txt" ! -name "RELEASE_MANIFEST.json" \
        | sed "s|^\./||" | sort | xargs sha256sum > SHA256SUMS.txt
      sha256sum -c SHA256SUMS.txt >/dev/null
    )

    echo "==> Generating RELEASE_MANIFEST.json"
    GIT_COMMIT="$(git -c safe.directory=/work -C /work rev-parse HEAD 2>/dev/null || echo unknown)"
    python3 - "$DIST_DIR" "$VERSION" "$GIT_COMMIT" <<PY
import datetime, hashlib, json, os, sys
from pathlib import Path

dist = Path(sys.argv[1])
version = sys.argv[2]
git_commit = sys.argv[3]

artifacts = []
for p in sorted(dist.rglob("*")):
    if not p.is_file():
        continue
    rel = p.relative_to(dist).as_posix()
    if rel in ("SHA256SUMS.txt", "RELEASE_MANIFEST.json"):
        continue
    parts = rel.split("/")
    platform = parts[0] if len(parts) > 1 else "other"
    variant = parts[1] if len(parts) > 2 else "other"
    h = hashlib.sha256()
    with p.open("rb") as f:
        for chunk in iter(lambda: f.read(1024 * 1024), b""):
            h.update(chunk)
    artifacts.append({
        "path": rel,
        "platform": platform,
        "variant": variant,
        "sizeBytes": p.stat().st_size,
        "sha256": h.hexdigest(),
    })

manifest = {
    "version": version,
    "gitCommit": git_commit,
    "builtAtUtc": datetime.datetime.now(datetime.timezone.utc).strftime("%Y-%m-%dT%H:%M:%SZ"),
    "artifactCount": len(artifacts),
    "artifacts": artifacts,
}
(dist / "RELEASE_MANIFEST.json").write_text(json.dumps(manifest, indent=2) + "\n", encoding="utf-8")
PY

    echo "==> Build complete! Artifacts written to dist/"
  '
