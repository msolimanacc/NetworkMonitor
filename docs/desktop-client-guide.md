# NetworkMonitor Desktop Client Guide

Guide for installing, updating, uninstalling, and using **NetworkMonitor Desktop** (`netmon-ui`)—along with the bundled anti-bypass daemon (`netmon-daemon`) and CLI (`netmon-cli`)—on **Linux**, **macOS**, and **Windows**.

Current release version: **`0.1.0`**.

> [!IMPORTANT]
> **HTTPS is enforced by default.** `netmon-ui` refuses plaintext `http://` URLs for non-loopback servers. Connect via `https://` over your LAN or NetBird mesh VPN, and trust your server's Caddy local root CA certificate on each desktop before signing in (or use a public Let's Encrypt domain).

---

## 1. Platform & Artifact Matrix

All Linux and Windows artifacts are produced in `dist/` by `packaging/build-all.sh`. macOS artifacts are built natively on macOS via `packaging/macos/build-macos.sh` or on GitHub Actions (`macos-latest` universal runner).

### Linux (`x86_64` / `amd64`)

| Format | Artifact (`dist/linux/desktop/`) | Best For | Package Dependencies / Notes |
| --- | --- | --- | --- |
| **Debian / Ubuntu `.deb`** | `networkmonitor-desktop_0.1.0_amd64.deb` | Debian 12+, Ubuntu 22.04/24.04+, Linux Mint, Pop!_OS | Installs `/usr/bin/{netmon-ui,netmon-daemon,netmon-cli}`, desktop entry, AppStream metadata, icons, and systemd unit |
| **RPM `.rpm`** | `networkmonitor-desktop-0.1.0-1.x86_64.rpm` | Fedora, RHEL/Rocky/Alma 9+, openSUSE | Uses distro-agnostic deps (`gtk3`, `libxkbcommon`, `mesa-libGL`, `dbus-libs`, `nftables`); optional appindicator recommended |
| **AppImage** | `NetworkMonitor-0.1.0-x86_64.AppImage` | Arch, Manjaro, Nix/immutable distros, portable runs | Self-contained Type-2 AppImage; keeps host graphics/GL drivers; works without root (extractable with `--appimage-extract`) |
| **Tarball `.tar.gz`** | `networkmonitor-desktop-0.1.0-linux-x86_64.tar.gz` | Custom prefixes, manual installs, scripting | Contains `bin/`, `share/applications/`, `share/icons/`, `systemd/netmon-daemon.service`, `install.sh`, `uninstall.sh` |

### macOS (`arm64` / `x86_64` / `universal`)

| Format | Artifact (`<arch>` = `arm64`, `x86_64`, or `universal`) | Best For | Notes |
| --- | --- | --- | --- |
| **Disk Image `.dmg`** | `NetworkMonitor-0.1.0-macos-<arch>.dmg` | Drag-and-drop install to `/Applications` | Bundles `NetworkMonitor.app` with `netmon-ui`, `netmon-daemon`, `netmon-cli` |
| **Installer `.pkg`** | `NetworkMonitor-Desktop-0.1.0-macos-<arch>.pkg` | Managed/MDM or scripted installs | Installs app bundle and optional daemon setup |
| **Tarball `.tar.gz`** | `NetworkMonitor-Desktop-0.1.0-macos-<arch>.tar.gz` | Portable/CI archive | Contains `NetworkMonitor.app` |
| **Homebrew Cask** | `packaging/homebrew/networkmonitor.rb` | Homebrew users | `brew install --cask` from your tap/repo |

### Windows (`x64`, Windows 10 / 11)

| Format | Artifact (`dist/windows/desktop/`) | Best For | Notes |
| --- | --- | --- | --- |
| **MSI Installer `.msi`** | `NetworkMonitor-Desktop-0.1.0-x64.msi` | Enterprise / GPO / Intune / silent installs | WiX v3 x64 MSI; installs under `%ProgramFiles%\NetworkMonitor`; supports `/qn` |
| **NSIS Installer `.exe`** | `NetworkMonitor-Desktop-Setup-0.1.0-x64.exe` | Interactive end-user setup | Installs binaries, PowerShell service scripts, Start Menu & Desktop shortcuts, Add/Remove Programs entry; supports `/S` |
| **Standalone `.exe`** | `netmon-ui.exe` | Quick run without installation | GUI subsystem build (no console window) |
| **Portable `.zip`** | `NetworkMonitor-Desktop-0.1.0-windows-x64.zip` | USB / zero-installer usage | Unpack anywhere and run `netmon-ui.exe` |

Every exported build includes `dist/SHA256SUMS.txt` and `dist/RELEASE_MANIFEST.json` for integrity verification.

---

## 2. Installation & Uninstallation

### Universal Linux Installer

For an automatic distro-aware install using the scripts in `packaging/linux/`:

```bash
# Auto-detect distro from /etc/os-release and install Desktop suite
sudo ./packaging/linux/install.sh --desktop

# Headless server install (CLI + daemon only, no GUI dependencies)
sudo ./packaging/linux/install.sh --cli-only
```

### Debian (12 / 13)

```bash
# Install
sudo apt update
sudo apt install ./networkmonitor-desktop_0.1.0_amd64.deb

# Uninstall (keep /etc/netmon)
sudo apt remove networkmonitor-desktop

# Full purge
sudo apt purge networkmonitor-desktop
```

### Ubuntu / Linux Mint / Pop!_OS

```bash
# Install (apt automatically resolves runtime dependencies)
sudo apt update
sudo apt install ./networkmonitor-desktop_0.1.0_amd64.deb

# Uninstall
sudo apt remove networkmonitor-desktop
```

> [!TIP]
> If you also host `dist/linux/repos/apt/` internally, users can install and update directly via `apt install networkmonitor-desktop`. See [Building and Packaging Guide](building-and-packaging.md#5-apt--rpm-repository-hosting).

### Fedora / RHEL / Rocky Linux / AlmaLinux

```bash
# Install (use dnf or yum)
sudo dnf install ./networkmonitor-desktop-0.1.0-1.x86_64.rpm

# Uninstall
sudo dnf remove networkmonitor-desktop
```

### openSUSE (Leap / Tumbleweed)

```bash
# Install
sudo zypper install --allow-unsigned-rpm ./networkmonitor-desktop-0.1.0-1.x86_64.rpm

# Uninstall
sudo zypper remove networkmonitor-desktop
```

### Arch Linux / Manjaro (AppImage)

Use the AppImage directly—no packaging conversion required:

```bash
chmod +x NetworkMonitor-0.1.0-x86_64.AppImage
./NetworkMonitor-0.1.0-x86_64.AppImage
```

If FUSE (`libfuse2`) is not installed, extract and run the AppImage without FUSE:

```bash
./NetworkMonitor-0.1.0-x86_64.AppImage --appimage-extract
./squashfs-root/AppRun
```

To uninstall an AppImage, simply delete the `.AppImage` file (and optionally `~/.config/networkmonitor`).

### Generic Linux Tarball (`.tar.gz`)

```bash
tar -xzf networkmonitor-desktop-0.1.0-linux-x86_64.tar.gz
cd networkmonitor-desktop-0.1.0-linux-x86_64
sudo ./install.sh

# Uninstall
sudo ./uninstall.sh
```

Note: `.deb` and `.rpm` packages install the systemd unit to `/usr/lib/systemd/system/netmon-daemon.service` pointing at `/usr/bin/netmon-daemon`, whereas the tarball installer places binaries under `/usr/local/bin/`.

### macOS (Apple Silicon & Intel)

Requires macOS 12.0 or later.

#### Install from `.dmg`

1. Open `NetworkMonitor-0.1.0-macos-universal.dmg` (or `-arm64` / `-x86_64`).
2. Drag **NetworkMonitor.app** into **Applications**.
3. Launch **NetworkMonitor** from Spotlight or Applications.

#### Install from `.pkg`

```bash
sudo installer -pkg NetworkMonitor-Desktop-0.1.0-macos-universal.pkg -target /
```

#### Install from `.tar.gz`

```bash
tar -xzf NetworkMonitor-Desktop-0.1.0-macos-universal.tar.gz
sudo mv NetworkMonitor-Desktop-0.1.0-macos-universal/NetworkMonitor.app /Applications/
```

#### Install via Homebrew Cask

Using the local cask definition (or your published Homebrew tap):

```bash
brew install --cask packaging/homebrew/networkmonitor.rb
```

#### Gatekeeper Note (Unsigned / Ad-hoc Builds)

If macOS blocks the first launch because the build is not notarized:

```bash
xattr -dr com.apple.quarantine /Applications/NetworkMonitor.app
```

Or open **System Settings → Privacy & Security** and click **Open Anyway**.

#### Optional Local Daemon (`launchd` + `pf` Anchor)

To enforce DNS Lock and anti-DoH/DoT blocking locally on macOS:

1. Register the `pf` anchor in `/etc/pf.conf`:
   ```bash
   sudo ./packaging/macos/setup-pf-anchor.sh
   ```
   The script safely adds:
   ```pf
   anchor "com.networkmonitor"
   load anchor "com.networkmonitor" from "/etc/pf.anchors/com.networkmonitor"
   ```
   (Use `--check` to verify or `--remove` to cleanly uninstall the anchor.)
2. Enroll the machine as a device with `netmon-cli up` (see [CLI & Server Guide](cli-server-guide.md)).
3. Install and start the LaunchDaemon (`agent-rust/deploy/com.networkmonitor.daemon.plist`):
   ```bash
   sudo cp agent-rust/deploy/com.networkmonitor.daemon.plist /Library/LaunchDaemons/
   sudo launchctl load -w /Library/LaunchDaemons/com.networkmonitor.daemon.plist
   ```

#### Uninstall on macOS

```bash
sudo launchctl unload -w /Library/LaunchDaemons/com.networkmonitor.daemon.plist 2>/dev/null || true
sudo rm -f /Library/LaunchDaemons/com.networkmonitor.daemon.plist
sudo pfctl -a com.networkmonitor -F all 2>/dev/null || true
sudo rm -rf /Applications/NetworkMonitor.app
rm -rf "$HOME/Library/Application Support/NetworkMonitor"
```

### Windows 10 / 11 (`x64`)

#### Interactive Install (NSIS `.exe` or `.msi`)

- **NSIS Setup**: Double-click `NetworkMonitor-Desktop-Setup-0.1.0-x64.exe` and follow the wizard. Creates Start Menu and Desktop shortcuts and registers in **Settings → Apps → Installed apps**.
- **MSI**: Double-click `NetworkMonitor-Desktop-0.1.0-x64.msi`. Installs to `C:\Program Files\NetworkMonitor\`.

#### Silent / Automated Install

```powershell
# Silent MSI install
msiexec /i NetworkMonitor-Desktop-0.1.0-x64.msi /qn /norestart

# Silent MSI uninstall
msiexec /x NetworkMonitor-Desktop-0.1.0-x64.msi /qn /norestart

# Silent NSIS install
.\NetworkMonitor-Desktop-Setup-0.1.0-x64.exe /S

# Silent NSIS uninstall
"C:\Program Files\NetworkMonitor\Uninstall.exe" /S
```

#### Local Firewall Daemon Service (PowerShell)

After enrolling the Windows PC with `netmon-cli.exe up` (run in an elevated PowerShell prompt; credentials are saved in `C:\ProgramData\NetworkMonitor\credentials.json`), register the background service:

```powershell
# Install and start the NetworkMonitorDaemon service (elevated PowerShell)
powershell -ExecutionPolicy Bypass -File "C:\Program Files\NetworkMonitor\install-service.ps1"

# Stop and remove the service (pass -RollbackFirewall to run netmon-cli.exe down / clean rules)
powershell -ExecutionPolicy Bypass -File "C:\Program Files\NetworkMonitor\uninstall-service.ps1" -RollbackFirewall
```

`install-service.ps1` registers `NetworkMonitorDaemon` via `sc.exe` (with a `SYSTEM`-level Scheduled Task fallback if the binary does not answer SCM) and restricts `C:\ProgramData\NetworkMonitor` ACLs to `SYSTEM` and `Administrators`. It accepts optional `-DnsIp`, `-ProtectedIp`, `-AllowInsecureHttp`, `-ForceScheduledTask`, and `-SkipStart` parameters.

#### Portable `.zip`

Extract `NetworkMonitor-Desktop-0.1.0-windows-x64.zip` and run `netmon-ui.exe`. User credentials are still stored in `%APPDATA%\NetworkMonitor\client.json`.

---

## 3. First-Time Setup & Connecting to Your Server

### 3.1 Trusting Caddy's Local Root CA (Internal HTTPS)

If your server uses Caddy's internal CA (default for LAN / NetBird IP deployments), export `root.crt` from the server's Caddy container:

```bash
docker compose cp caddy:/data/caddy/pki/authorities/local/root.crt ./netmon-root-ca.crt
```

Install the certificate on each desktop OS:

- **Debian / Ubuntu**:
  ```bash
  sudo cp netmon-root-ca.crt /usr/local/share/ca-certificates/netmon-root-ca.crt
  sudo update-ca-certificates
  ```
- **Fedora / RHEL / Rocky / Alma**:
  ```bash
  sudo cp netmon-root-ca.crt /etc/pki/ca-trust/source/anchors/netmon-root-ca.crt
  sudo update-ca-trust
  ```
- **openSUSE**:
  ```bash
  sudo cp netmon-root-ca.crt /etc/pki/trust/anchors/netmon-root-ca.crt
  sudo update-ca-certificates
  ```
- **Arch / Manjaro**:
  ```bash
  sudo trust anchor --store netmon-root-ca.crt
  ```
- **macOS**:
  ```bash
  sudo security add-trusted-cert -d -r trustRoot -k /Library/Keychains/System.keychain netmon-root-ca.crt
  ```
- **Windows (PowerShell as Administrator)**:
  ```powershell
  Import-Certificate -FilePath .\netmon-root-ca.crt -CertStoreLocation Cert:\LocalMachine\Root
  ```

### 3.2 Signing In

1. Launch **NetworkMonitor Desktop**.
2. Enter your **Server URL**:
   - **Home LAN**: `https://192.0.2.10` (replace with your server IP or hostname)
   - **Remote via NetBird**: `https://100.64.x.y` (your server's NetBird IP or MagicDNS name)
   - **Local testing only**: `http://127.0.0.1:8080` (the default field value; loopback HTTP is permitted)
3. Enter your **Username** and **Password** and click **Sign In** (or press **Enter**).

Session tokens are persisted with strict permissions (`0600` on Unix; current user + `SYSTEM` + `Administrators` ACL on Windows) at:

| OS | Config File Path |
| --- | --- |
| **Linux** | `$XDG_CONFIG_HOME/networkmonitor/client.json` (default: `~/.config/networkmonitor/client.json`) |
| **macOS** | `~/Library/Application Support/NetworkMonitor/client.json` |
| **Windows** | `%APPDATA%\NetworkMonitor\client.json` |

---

## 4. Using the Desktop App

The window uses a dark NOC theme (`1080×720` default, `720×480` minimum) with a status top bar showing the colored health dot, current `Mode`, tab selector, and **Refresh** button.

### 4.1 Live Feed Tab

Streams real-time DNS queries over WebSocket (`/ws/events`), newest first, capped at **200 entries** in memory.

- **Blocked only**: Checkbox to hide `ALLOW` rows and focus strictly on blocked lookups.
- **On blocked (`DENY`) rows**:
  - **Self-approve users & Admins** (`canSelfApprove = true` or role `Admin`): 1-click **Allow 15m**, **Allow 1h**, or **Forever** buttons create rules immediately.
  - **Request-only users** (`canSelfApprove = false`): Shows an amber banner (*"Request-Only account (Admin approval required)"*) and a single **Request Approval** button (requests a 60-minute allow for Admin review).
- **On allowed (`ALLOW`) rows**: Click **Deny** to create a deny rule for that domain.
- Each row displays the verdict badge (`DENY` / `ALLOW`), domain, query type (`A`, `AAAA`, etc.), latency in `ms`, and client IP.

### 4.2 Devices Tab

- **Local `netmon-daemon` status card**: Polls the local daemon IPC endpoint every **30 seconds** (or immediately via **Recheck**) and displays:
  - `running` — Daemon process status
  - `firewall` — Anti-bypass firewall rules active
  - `dnsLocked` — Outbound DNS locked to NetworkMonitor (`:53`), DoT (`:853`) and known DoH IPs (`:443`) blocked
  - `mode` — Effective master mode (`Strict`, `MonitorOnly`, `Lockdown`)
  - Local IPC paths: `/run/netmon/daemon.sock` (Linux/macOS), `\\.\pipe\NetworkMonitorDaemon` (Windows).
- **Your Devices list**: Lists devices registered to your account with override mode, `FW` / `DNS` lock indicators, LAN IP, and `NB:<NetBird IP>`. Click a device name to select it as the target scope for new rules and preset toggles (selection is persisted in `client.json`).

### 4.3 Rules & Presets Tab

- **Add Rule form**:
  - **Pattern**: Exact domain or wildcard (e.g., `*.github.com`). Rules created from the UI use `Wildcard` match type.
  - **Action**: `Allow` or `Deny`.
  - **Min**: Optional duration in minutes (defaults to `60`; leave blank or non-positive for permanent).
  - Click **Add Rule** (or **Request Allow** for request-only accounts).
- **Service Presets**: Cards showing preset display name, category, and domain count, with **Enable** and **Disable** buttons applied to the currently selected device scope (or user scope if no device is selected).
- **Active Rules**: Lists active rules with action, pattern, and scope. Rules you are permitted to remove show a **Delete** button.

### 4.4 Settings Tab

Displays:
- Connected **Server** URL
- Signed-in **User**, **Role**, and **CanSelfApprove** flag
- **WebSocket live stream** state (`connected` or `connecting...`)
- **Sign Out** button: immediately disconnects the WebSocket, wipes local `client.json`, resets UI state, and notifies the server logout endpoint.

### 4.5 System Tray Badge States

Both the system tray icon (when supported by the desktop environment) and the top-bar status dot reflect the same three states:

| Color | State | Tooltip | Condition |
| --- | --- | --- | --- |
| **Green** | `ConnectedLocked` | `NetworkMonitor: Connected & DNS Locked` | Signed in, master mode is not `Lockdown`/`MonitorOnly`, and local `netmon-daemon` reports `running`, `dnsLocked`, and `firewallActive` |
| **Amber** | `MonitorOrBypass` | `NetworkMonitor: Monitor / Bypass` | Signed in, and either master mode is `MonitorOnly` OR local `netmon-daemon` IPC is unreachable / not locked |
| **Red** | `LockdownOrDisconnected` | `NetworkMonitor: Lockdown / Disconnected` | Signed out, OR master mode is `Lockdown` |

> [!NOTE]
> On minimal window managers, headless environments, or Wayland sessions without an AppIndicator host, `netmon-ui` gracefully runs window-only without crashing.

---

## 5. CLI Flags (`netmon-ui`)

```bash
netmon-ui --version   # or -V  -> prints "netmon-ui 0.1.0"
netmon-ui --help      # or -h  -> prints brief usage and exits
```

Enable verbose logging with `RUST_LOG`:

```bash
RUST_LOG=debug netmon-ui
```

---

## 6. Troubleshooting

| Symptom | Cause | Resolution |
| --- | --- | --- |
| `Plaintext http:// to non-loopback hosts is refused by default` | Server URL uses `http://` to a LAN/VPN host | Switch the URL to `https://` and trust the Caddy root CA (Section 3.1). |
| TLS / certificate verification error on sign-in | Caddy local root CA not trusted by OS | Export `root.crt` from the server and import it into your OS trust store (Section 3.1). |
| `IPC unreachable (start netmon-daemon for local lock)` | `netmon-daemon` is not running or device is not enrolled | Enroll with `netmon-cli up`, then start `netmon-daemon` via `systemd` / `launchd` / Windows service. The Desktop UI still works normally for remote monitoring & rule management. |
| Tray badge stays **Amber** even when signed in | Mode is `MonitorOnly` or `netmon-daemon` is not enforcing firewall rules | Open the **Devices** tab to verify `running=true | firewall=true | dnsLocked=true` and check server master mode. |
| No system tray icon appears on Linux | Missing AppIndicator/StatusNotifier host or Wayland-only session | Expected fallback—the app runs window-only. Use the top-bar colored dot for live status. |
| AppImage fails with `dlopen(): error loading libfuse.so.2` | FUSE 2 not installed | Run `./NetworkMonitor-0.1.0-x86_64.AppImage --appimage-extract` and launch `./squashfs-root/AppRun`. |
| Windows SmartScreen warning | Binary is not Authenticode-signed | Click **More info → Run anyway** after verifying the SHA-256 checksum against `dist/SHA256SUMS.txt`. |
| macOS Gatekeeper blocks launch | App is unsigned/ad-hoc signed | Run `xattr -dr com.apple.quarantine /Applications/NetworkMonitor.app`. |
| Session expired banner | JWT and refresh token invalidated or revoked | Sign in again; expired `client.json` is automatically removed. |
