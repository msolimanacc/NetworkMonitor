#!/usr/bin/env bash
set -euo pipefail

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
REPO_ROOT="$(cd "$SCRIPT_DIR/../.." && pwd)"
DIST_LINUX="${1:-$REPO_ROOT/dist/linux}"

REPOS_DIR="$DIST_LINUX/repos"
APT_DIR="$REPOS_DIR/apt"
RPM_DIR="$REPOS_DIR/rpm"

rm -rf "$APT_DIR" "$RPM_DIR"
mkdir -p "$APT_DIR/pool/main/n/networkmonitor" "$RPM_DIR"

# ---------------------------------------------------------------------------
# 1. APT repository
# ---------------------------------------------------------------------------
shopt -s nullglob
DEB_FILES=("$DIST_LINUX/desktop/"*.deb "$DIST_LINUX/cli/"*.deb)
shopt -u nullglob

if [[ ${#DEB_FILES[@]} -eq 0 ]]; then
  echo "WARNING: no .deb files found under $DIST_LINUX/{desktop,cli}" >&2
else
  for f in "${DEB_FILES[@]}"; do
    cp -f "$f" "$APT_DIR/pool/main/n/networkmonitor/"
  done

  if ! command -v dpkg-scanpackages >/dev/null 2>&1; then
    echo "ERROR: dpkg-scanpackages not found (install dpkg-dev)" >&2
    exit 1
  fi

  (
    cd "$APT_DIR"
    dpkg-scanpackages --multiversion pool /dev/null > Packages
    gzip -9 -k -f Packages
    DATE_UTC="$(LC_ALL=C date -Ru)"
    ARCHES="$(find pool -name '*.deb' -exec dpkg-deb -f {} Architecture \; | sort -u | tr '\n' ' ' | sed 's/ *$//')"
    {
      echo "Origin: NetworkMonitor"
      echo "Label: NetworkMonitor"
      echo "Suite: stable"
      echo "Codename: stable"
      echo "Date: ${DATE_UTC}"
      echo "Architectures: ${ARCHES}"
      echo "Components: main"
      echo "Description: NetworkMonitor APT package repository"
      echo "MD5Sum:"
      for p in Packages Packages.gz; do
        printf " %s %16d %s\n" "$(md5sum "$p" | awk '{print $1}')" "$(wc -c < "$p")" "$p"
      done
      echo "SHA256:"
      for p in Packages Packages.gz; do
        printf " %s %16d %s\n" "$(sha256sum "$p" | awk '{print $1}')" "$(wc -c < "$p")" "$p"
      done
    } > Release
  )
  echo "Generated APT repo at $APT_DIR"
fi

# ---------------------------------------------------------------------------
# 2. RPM repository
# ---------------------------------------------------------------------------
shopt -s nullglob
RPM_FILES=("$DIST_LINUX/desktop/"*.rpm "$DIST_LINUX/cli/"*.rpm)
shopt -u nullglob

if [[ ${#RPM_FILES[@]} -eq 0 ]]; then
  echo "WARNING: no .rpm files found under $DIST_LINUX/{desktop,cli}" >&2
else
  for f in "${RPM_FILES[@]}"; do
    cp -f "$f" "$RPM_DIR/"
  done

  if ! command -v createrepo_c >/dev/null 2>&1; then
    echo "ERROR: createrepo_c not found" >&2
    exit 1
  fi

  createrepo_c --quiet "$RPM_DIR"
  echo "Generated RPM repo at $RPM_DIR"
fi
