# Building, Packaging & Releasing NetworkMonitor Clients

Guide for building all Linux, Windows, and macOS desktop/CLI artifacts, verifying checksums, hosting APT/RPM repositories and Homebrew formulas, and cutting releases with GitHub Actions.

Current workspace version (`agent-rust/Cargo.toml`): **`0.1.0`**.

---

## 1. Build Matrix: Docker (Linux Host) vs Native macOS

| Target Platform | Artifacts Produced | Built In |
| --- | --- | --- |
| **Linux Desktop (`x86_64`)** | `.deb`, `.rpm`, `.AppImage`, `.tar.gz` | Linux Docker (`packaging/build-all.sh`) |
| **Linux CLI (`x86_64`)** | `.deb`, `.rpm`, static **musl** `.tar.gz` | Linux Docker (`packaging/build-all.sh`) |
| **Linux Package Repos** | `dist/linux/repos/apt/`, `dist/linux/repos/rpm/` | Linux Docker (`packaging/build-all.sh`) |
| **Windows Desktop (`x64`)** | `netmon-ui.exe`, NSIS Setup `.exe`, WiX `.msi`, portable `.zip` | Linux Docker cross-compile (`x86_64-pc-windows-gnu` + `makensis` + `wixl`) **or** GitHub Actions (`windows-latest`, MSVC) |
| **Windows CLI (`x64`)** | `netmon-cli.exe`, `netmon-daemon.exe`, NSIS Setup `.exe`, WiX `.msi`, portable `.zip` | Linux Docker cross-compile **or** GitHub Actions (`windows-latest`, MSVC) |
| **macOS Desktop & CLI (`arm64` / `x86_64` / `universal`)** | `.dmg`, Desktop `.pkg`, CLI `.pkg`, Desktop `.tar.gz`, CLI `.tar.gz` | Native macOS (`packaging/macos/build-macos.sh`) **or** GitHub Actions (`macos-latest` universal runner) |

> [!NOTE]
> Apple SDKs, `hdiutil`, `pkgbuild`, `productbuild`, and `lipo` require macOS. You do **not** need a local Mac to publish macOS universal binaries—use `.github/workflows/release-clients.yml` on GitHub Actions (`macos-latest`).

---

## 2. Local Build Using Docker (`packaging/build-all.sh`)

### Prerequisites

- Docker Engine (no local `rustc`, `cargo`, `rpmbuild`, `makensis`, or `wixl` required on the host).
- Network access on the first run to build `netmon-packager` from `packaging/Dockerfile.packager` (`rust:bookworm`, glibc 2.36 for broad Linux distro compatibility) and fetch Cargo crates.

### Run the Full Build

```bash
bash packaging/build-all.sh
```

On subsequent runs, skip rebuilding the Docker packager image:

```bash
bash packaging/build-all.sh --no-docker-build
```

What `packaging/build-all.sh` runs inside `netmon-packager` (using persistent volume `netmon_cargo_cache` and isolated `CARGO_TARGET_DIR=/tmp/cargo-target` to keep `agent-rust/` clean of root-owned files):

1. `cargo test --workspace`
2. `cargo clippy --workspace --all-targets -- -D warnings`
3. Linux glibc release build: `cargo build --workspace --release`
4. Linux static musl release build: `cargo build --release --target x86_64-unknown-linux-musl -p netmon-cli -p netmon-daemon`
5. Windows x64 cross-compile: `cargo build --release --target x86_64-pc-windows-gnu -p netmon-cli -p netmon-daemon -p netmon-ui`
6. Linux packaging scripts:
   - `packaging/linux/build-deb.sh`
   - `packaging/linux/build-rpm.sh`
   - `packaging/linux/build-appimage.sh` (Type-2 runtime, no FUSE needed to pack)
   - `packaging/linux/build-tarball.sh`
   - `packaging/linux/generate-repos.sh`
7. Windows packaging script:
   - `packaging/windows/build-windows.sh <version> <win_bin_dir> <out_dir>` (NSIS `.exe`, `wixl -a x64` `.msi`, portable `.zip`)
8. Integrity metadata:
   - `dist/SHA256SUMS.txt`
   - `dist/RELEASE_MANIFEST.json`
9. Restores host ownership on `dist/`.

### Regenerating Icons / Assets

Icons are generated deterministically using pure Python stdlib (no Pillow required):

```bash
python3 packaging/scripts/generate-icons.py
```

Outputs:
- `packaging/assets/icons/hicolor/{16x16,32x32,48x48,64x64,128x128,256x256,512x512}/apps/networkmonitor.png`
- `packaging/assets/networkmonitor.ico` (multi-res PNG frames 16/32/48/256)
- `packaging/assets/networkmonitor.icns` (Apple ICNS frames `ic07`/`ic08`/`ic09`)

---

## 3. Native macOS Build (`packaging/macos/build-macos.sh`)

On macOS 12+ with Xcode Command Line Tools and Rust installed:

```bash
# Universal binary (arm64 + x86_64 via lipo)
./packaging/macos/build-macos.sh --arch universal

# Or build a single architecture
./packaging/macos/build-macos.sh --arch arm64
./packaging/macos/build-macos.sh --arch x86_64
```

Outputs:
- `NetworkMonitor-0.1.0-macos-<arch>.dmg`
- `NetworkMonitor-Desktop-0.1.0-macos-<arch>.pkg`
- `NetworkMonitor-Desktop-0.1.0-macos-<arch>.tar.gz`
- `NetworkMonitor-CLI-0.1.0-macos-<arch>.pkg`
- `networkmonitor-cli-0.1.0-macos-<arch>.tar.gz`

---

## 4. Exported `dist/` Directory Layout & Checksum Verification

```text
dist/
├── SHA256SUMS.txt
├── RELEASE_MANIFEST.json
├── linux/
│   ├── desktop/
│   │   ├── networkmonitor-desktop_0.1.0_amd64.deb
│   │   ├── networkmonitor-desktop-0.1.0-1.x86_64.rpm
│   │   ├── NetworkMonitor-0.1.0-x86_64.AppImage
│   │   └── networkmonitor-desktop-0.1.0-linux-x86_64.tar.gz
│   ├── cli/
│   │   ├── networkmonitor-cli_0.1.0_amd64.deb
│   │   ├── networkmonitor-cli-0.1.0-1.x86_64.rpm
│   │   └── networkmonitor-cli-0.1.0-linux-x86_64-musl.tar.gz
│   └── repos/
│       ├── apt/
│       │   ├── Packages
│       │   ├── Packages.gz
│       │   ├── Release
│       │   └── *.deb
│       └── rpm/
│           ├── repodata/repomd.xml
│           └── *.rpm
└── windows/
    ├── desktop/
    │   ├── netmon-ui.exe
    │   ├── NetworkMonitor-Desktop-Setup-0.1.0-x64.exe
    │   ├── NetworkMonitor-Desktop-0.1.0-x64.msi
    │   └── NetworkMonitor-Desktop-0.1.0-windows-x64.zip
    └── cli/
        ├── netmon-cli.exe
        ├── netmon-daemon.exe
        ├── NetworkMonitor-CLI-Setup-0.1.0-x64.exe
        ├── NetworkMonitor-CLI-0.1.0-x64.msi
        └── networkmonitor-cli-0.1.0-windows-x64.zip
```

*(macOS builds add `NetworkMonitor-0.1.0-macos-<arch>.dmg`, `NetworkMonitor-Desktop-0.1.0-macos-<arch>.pkg`, `NetworkMonitor-Desktop-0.1.0-macos-<arch>.tar.gz`, `NetworkMonitor-CLI-0.1.0-macos-<arch>.pkg`, and `networkmonitor-cli-0.1.0-macos-<arch>.tar.gz`.)*

### Verify Checksums

```bash
cd dist && sha256sum -c SHA256SUMS.txt
```

On Windows PowerShell:

```powershell
Get-FileHash .\NetworkMonitor-Desktop-0.1.0-x64.msi -Algorithm SHA256
```

`dist/` is listed in `.gitignore` and should not be committed to Git.

---

## 5. APT & RPM Repository Hosting

Serve `dist/linux/repos/` from any static HTTPS host (e.g., Caddy, Nginx, GitHub Pages, or an internal LAN server).

### Debian / Ubuntu Client Setup (APT)

```bash
echo "deb [trusted=yes] https://pkg.example.com/apt ./" | \
  sudo tee /etc/apt/sources.list.d/networkmonitor.list
sudo apt update
sudo apt install networkmonitor-desktop   # or: networkmonitor-cli
```

*(For production public repositories, sign `Release` with GPG into `InRelease` / `Release.gpg` and replace `[trusted=yes]` with `[signed-by=/etc/apt/keyrings/networkmonitor.gpg]`.)*

### Fedora / RHEL / Rocky / AlmaLinux Client Setup (RPM)

```ini
# /etc/yum.repos.d/networkmonitor.repo
[networkmonitor]
name=NetworkMonitor Packages
baseurl=https://pkg.example.com/rpm/
enabled=1
gpgcheck=0
```

```bash
sudo dnf install networkmonitor-desktop   # or: networkmonitor-cli
```

---

## 6. Homebrew Tap Usage (macOS)

The repository includes both Homebrew definitions under `packaging/homebrew/`:

- **Desktop Cask**: `packaging/homebrew/networkmonitor.rb` (macOS 12+; installs `NetworkMonitor.app` and links `netmon-cli` and `netmon-daemon`)
- **Headless CLI Formula**: `packaging/homebrew/networkmonitor-cli.rb` (macOS universal and Linux `x86_64` musl; includes `brew services` integration via `sudo brew services start networkmonitor-cli`)

After publishing a release, update the `version`, `url`, and `sha256` fields in both Ruby files using `dist/SHA256SUMS.txt`, and publish them to your `homebrew-networkmonitor` tap:

```bash
brew tap <your-org>/networkmonitor
brew install --cask networkmonitor   # Desktop app
brew install networkmonitor-cli      # Headless CLI & daemon
```

---

## 7. Automated Releases via GitHub Actions

The workflow at `.github/workflows/release-clients.yml` automates testing, building, smoke testing, and publishing releases across all three OSes:

| Job | Runner | Purpose |
| --- | --- | --- |
| `test` | `ubuntu-latest` | `cargo test --workspace` and `cargo clippy --workspace --all-targets -- -D warnings` |
| `build-linux` | `ubuntu-latest` | Builds `.deb`, `.rpm`, `.AppImage`, `.tar.gz` (desktop + static musl CLI), APT/RPM repos, and runs multi-distro smoke tests (`debian:12`, `ubuntu:24.04`, `fedora:41`, `alpine:latest`) |
| `build-windows` | `windows-latest` | Builds native MSVC x64 binaries, NSIS `.exe` installers, WiX `.msi` installers, and portable `.zip` bundles |
| `build-macos` | `macos-latest` | Builds `aarch64-apple-darwin` + `x86_64-apple-darwin`, merges universal binaries via `lipo`, and packages `.dmg`, `.pkg`, and `.tar.gz` |
| `release` | `ubuntu-latest` | Aggregates artifacts, generates `SHA256SUMS.txt`, and publishes a GitHub Release (`softprops/action-gh-release@v2`) |

### Triggering a Release

1. Bump `version` in `agent-rust/Cargo.toml` (`[workspace.package]`).
2. Commit and push a version tag:
   ```bash
   git tag -a v0.1.0 -m "Release v0.1.0"
   git push origin v0.1.0
   ```
3. Or trigger manually from **GitHub → Actions → Release Clients → Run workflow** (set `create_release` to `true` to publish a GitHub Release, or `false` for a dry-run artifact build).

Pull requests touching `agent-rust/**` or `packaging/**` automatically run the test and build jobs without creating a release.
