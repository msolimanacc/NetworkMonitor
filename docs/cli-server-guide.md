# NetworkMonitor CLI & Headless Server Guide

Guide for installing, enrolling, running, securing, and troubleshooting **NetworkMonitor** on headless servers using **`netmon-cli`** and **`netmon-daemon`**.

Current release version: **`0.1.0`**.

---

## 1. Server CLI Artifact Matrix

The CLI packages contain **zero GUI/X11/Wayland dependencies** and are ideal for Proxmox VE hosts, LXC containers, Raspberry Pi, NAS appliances, Alpine Linux, Windows Server, and headless Macs.

### Linux (`x86_64` / `amd64`)

| Format | Artifact (`dist/linux/cli/`) | Best For | Notes |
| --- | --- | --- | --- |
| **Debian / Ubuntu `.deb`** | `networkmonitor-cli_0.1.0_amd64.deb` | Debian, Ubuntu, Proxmox VE, Debian LXC | Installs `/usr/bin/netmon-cli`, `/usr/bin/netmon-daemon`, `/usr/lib/systemd/system/netmon-daemon.service`, `/etc/netmon` |
| **RPM `.rpm`** | `networkmonitor-cli-0.1.0-1.x86_64.rpm` | Fedora, RHEL, Rocky, AlmaLinux, openSUSE | Headless RPM depending on `nftables` |
| **Static musl `.tar.gz`** | `networkmonitor-cli-0.1.0-linux-x86_64-musl.tar.gz` | Alpine Linux, BusyBox, older distros, containers | 100% statically linked `netmon-cli` + `netmon-daemon`; no glibc dependency |

### Windows Server / x64

| Format | Artifact (`dist/windows/cli/`) | Best For | Notes |
| --- | --- | --- | --- |
| **MSI Installer `.msi`** | `NetworkMonitor-CLI-0.1.0-x64.msi` | Silent server deployment (`msiexec /qn`) | Adds install dir to system `PATH` |
| **NSIS Setup `.exe`** | `NetworkMonitor-CLI-Setup-0.1.0-x64.exe` | Interactive setup (supports `/S`) | Installs `netmon-cli.exe`, `netmon-daemon.exe`, PowerShell service scripts; updates `PATH` |
| **Standalone `.exe`** | `netmon-cli.exe`, `netmon-daemon.exe` | Scripting / ad-hoc copy | Place in a directory on `PATH` |
| **Portable `.zip`** | `networkmonitor-cli-0.1.0-windows-x64.zip` | Zero-installer server deployment | Contains binaries and service scripts |

### macOS (`arm64` / `x86_64` / `universal`)

| Format | Artifact (`<arch>` = `arm64`, `x86_64`, or `universal`) | Best For | Notes |
| --- | --- | --- | --- |
| **Installer `.pkg`** | `NetworkMonitor-CLI-0.1.0-macos-<arch>.pkg` | Headless macOS / MDM | Installs `netmon-cli` and `netmon-daemon` |
| **Tarball `.tar.gz`** | `networkmonitor-cli-0.1.0-macos-<arch>.tar.gz` | Manual install / CI | Standalone archives |
| **Homebrew Formula** | `packaging/homebrew/networkmonitor-cli.rb` | Homebrew users | Installs `netmon-cli` and `netmon-daemon` |

---

## 2. Installation & Background Service Setup

### 2.1 Linux — Debian / Ubuntu / Proxmox VE / Debian LXC (`.deb`)

Ensure `nftables` is installed and enabled before enforcing firewall rules:

```bash
sudo apt update
sudo apt install -y nftables ./networkmonitor-cli_0.1.0_amd64.deb
```

> [!NOTE]
> For **unprivileged Proxmox LXC containers**, modifying kernel `nftables` inside the container requires nesting/netfilter permissions or enrolling with `--no-firewall` and enforcing at the Proxmox host or router.

After enrolling (Section 4), enable and start the daemon:

```bash
sudo systemctl daemon-reload
sudo systemctl enable --now netmon-daemon
sudo systemctl status netmon-daemon
```

The packaged systemd unit (`/usr/lib/systemd/system/netmon-daemon.service`) is hardened with `AmbientCapabilities=CAP_NET_ADMIN CAP_NET_RAW`, `NoNewPrivileges=true`, `ProtectSystem=strict`, `ProtectHome=true`, `PrivateTmp=true`, `PrivateDevices=true`, `MemoryDenyWriteExecute=true`, `RestrictAddressFamilies=AF_UNIX AF_INET AF_INET6 AF_NETLINK`, `UMask=0077`, and only executes when `/etc/netmon/credentials.json` exists (`ConditionPathExists`).

### 2.2 Linux — Fedora / RHEL / Rocky / AlmaLinux (`.rpm`)

```bash
sudo dnf install -y nftables ./networkmonitor-cli-0.1.0-1.x86_64.rpm
# Enroll first (Section 4), then:
sudo systemctl enable --now netmon-daemon
```

### 2.3 Linux — Alpine / Static musl (`.tar.gz`)

```bash
tar -xzf networkmonitor-cli-0.1.0-linux-x86_64-musl.tar.gz
cd networkmonitor-cli-0.1.0-linux-x86_64-musl
# Run the included installer (copies binaries to /usr/local/bin/)
sudo ./install-cli.sh
```

Or copy manually on Alpine (no systemd):

```sh
sudo install -m 0755 bin/netmon-cli bin/netmon-daemon /usr/local/bin/
sudo mkdir -m 0700 -p /etc/netmon
```

On Alpine/OpenRC, run `netmon-daemon` under OpenRC or `supervisord` with `CAP_NET_ADMIN` / root privileges:

```sh
sudo netmon-daemon --config-dir /etc/netmon --socket /run/netmon/daemon.sock
```

### 2.4 Linux — Universal Auto-Installer

```bash
sudo ./packaging/linux/install.sh --cli-only
```

### 2.5 Raspberry Pi

On 64-bit Raspberry Pi OS (Debian Bookworm/Trixie), build or download the `arm64` CLI package/musl binary, install `nftables`, enroll with `netmon-cli up`, and enable `netmon-daemon.service` with `systemctl`.

### 2.6 Windows Server

1. Install via MSI (silent) or NSIS:
   ```powershell
   msiexec /i NetworkMonitor-CLI-0.1.0-x64.msi /qn /norestart
   ```
   (or `.\NetworkMonitor-CLI-Setup-0.1.0-x64.exe /S`).
2. Default config directory on Windows: **`C:\ProgramData\NetworkMonitor`** (`%PROGRAMDATA%\NetworkMonitor`).
3. Enroll in an elevated PowerShell prompt (Section 4).
4. Register and start the `NetworkMonitorDaemon` background service (via `sc.exe`, with automatic `SYSTEM` Scheduled Task fallback; supports `-DnsIp`, `-ProtectedIp`, `-AllowInsecureHttp`, `-ForceScheduledTask`, `-SkipStart`):
   ```powershell
   powershell -ExecutionPolicy Bypass -File "C:\Program Files\NetworkMonitor CLI\install-service.ps1"
   ```
   To stop and remove the service (add `-RollbackFirewall` to remove rules and/or `-RemoveConfig` to delete `credentials.json`):
   ```powershell
   powershell -ExecutionPolicy Bypass -File "C:\Program Files\NetworkMonitor CLI\uninstall-service.ps1" -RollbackFirewall
   ```

### 2.7 macOS

1. Install via `.pkg`, `.tar.gz`, or Homebrew Formula:
   ```bash
   sudo installer -pkg NetworkMonitor-CLI-0.1.0-macos-universal.pkg -target /
   # or via Homebrew formula:
   brew install packaging/homebrew/networkmonitor-cli.rb
   ```
2. Register the `pf` anchor in `/etc/pf.conf` (supports `--check` and `--remove`):
   ```bash
   sudo ./packaging/macos/setup-pf-anchor.sh
   ```
   `netmon-daemon` verifies that active `pf` rules reference `anchor "com.networkmonitor"` before loading `/etc/pf.anchors/com.networkmonitor` so it never silently fails open.
3. Enroll the host (Section 4).
4. Load the LaunchDaemon (`agent-rust/deploy/com.networkmonitor.daemon.plist`):
   ```bash
   sudo cp agent-rust/deploy/com.networkmonitor.daemon.plist /Library/LaunchDaemons/
   sudo launchctl load -w /Library/LaunchDaemons/com.networkmonitor.daemon.plist
   ```

   > [!NOTE]
   > Check that the `--config-dir` in the plist matches where you stored `credentials.json` (by default `netmon-cli` uses `/etc/netmon` on Unix; the sample plist passes `/Library/Application Support/NetworkMonitor`).

---

## 3. Command & Flag Reference

### 3.1 `netmon-cli`

Top-level flags:
- `--version` / `-V` — Print version (`netmon-cli 0.1.0`)
- `--help` / `-h` — Print help

#### `netmon-cli up`

Enroll this server with a Setup Key, save `credentials.json`, fetch the live policy, and (unless skipped or disabled on the server) apply OS firewall rules.

| Flag | Required | Default | Description |
| --- | --- | --- | --- |
| `--server <URL>` | Yes | — | NetworkMonitor server base URL (e.g., `https://192.0.2.10`) |
| `--setup-key-file <PATH>` | One of key options | — | Read Setup Key from a restricted file (recommended) |
| `--setup-key-stdin` | One of key options | `false` | Read Setup Key from `stdin` (recommended for automation) |
| `--setup-key <KEY>` | One of key options | — | Pass Setup Key directly on command line (**emits warning**: exposed in `ps` / shell history) |
| *(env)* `NETMON_SETUP_KEY` | One of key options | — | Environment variable fallback if no key flag is provided |
| `--name <NAME>` | No | Hostname | Friendly display name shown in the Admin portal |
| `--lan-ip <IP>` | No | — | LAN IP address reported during enrollment |
| `--netbird-ip <IP>` | No | — | NetBird mesh IP reported during enrollment |
| `--dns-ip <IP>` | No | Server's `dnsServer` | Explicit DNS server IP override when the server returns a hostname instead of an IP |
| `--protected-ip <IP>` | No (repeatable) | — | Control-plane, gateway, SSH, or NetBird VPS IPs always exempted from blocking |
| `--allow-insecure-http` | No | `false` | Allow plaintext `http://` / `ws://` to non-loopback servers (**NOT recommended**) |
| `--no-firewall` | No | `false` | Enroll and save credentials without modifying host firewall rules |
| `--config-dir <PATH>` | No | `/etc/netmon` (Unix)<br>`C:\ProgramData\NetworkMonitor` (Windows) | Directory where `credentials.json` is written |

Setup key resolution order: `--setup-key` → `--setup-key-file` → `--setup-key-stdin` → `NETMON_SETUP_KEY`.

#### `netmon-cli status`

Display saved enrollment details, server health (`GET /health`), and live policy summary.

| Flag | Default | Description |
| --- | --- | --- |
| `--config-dir <PATH>` | Platform default | Directory containing `credentials.json` |

#### `netmon-cli policy`

Fetch and print the live policy for this enrolled server (`JSON` by default).

| Flag | Default | Description |
| --- | --- | --- |
| `--config-dir <PATH>` | Platform default | Directory containing `credentials.json` |
| `--summary` | `false` | Print a compact human-readable summary instead of pretty JSON |

#### `netmon-cli down`

Roll back OS firewall rules and delete `credentials.json`.

| Flag | Default | Description |
| --- | --- | --- |
| `--config-dir <PATH>` | Platform default | Directory containing `credentials.json` |

#### `netmon-cli firewall-preview`

Print the exact OS firewall script that would be applied, without modifying host state.

| Flag | Required | Default | Description |
| --- | --- | --- | --- |
| `--dns-ip <IP>` | Yes | — | Allowed NetworkMonitor DNS server IP |
| `--dns-port <PORT>` | No | `53` | Allowed DNS port |
| `--protected-ip <IP>` | No (repeatable) | — | Protected control-plane/VPN IPs to exempt |
| `--os <OS>` | No | `linux` | Target platform: `linux`, `windows`, or `macos` |

### 3.2 `netmon-daemon`

Privileged background daemon that enforces DNS Lock & Anti-DoH/DoT rules, sends heartbeats every **30 seconds**, listens for instant WebSocket commands, and exposes the local IPC endpoint.

| Flag | Default | Description |
| --- | --- | --- |
| `--config-dir <PATH>` | `/etc/netmon` (Unix)<br>`C:\ProgramData\NetworkMonitor` (Windows) | Directory containing `credentials.json` (and `ipc.token` on Windows) |
| `--socket <ENDPOINT>` | `/run/netmon/daemon.sock` (Unix)<br>`\\.\pipe\NetworkMonitorDaemon` (Windows) | Local IPC Unix socket path or Windows named pipe |
| `--dns-ip <IP>` | From `credentials.json` | Explicit DNS server IP override when `dnsServer` is a hostname |
| `--protected-ip <IP>` | — | Repeatable protected control-plane/VPN IPs always exempted from blocking |
| `--allow-insecure-http` | `false` | Allow plaintext `http://` / `ws://` to non-loopback servers (**NOT recommended**) |
| `--mock-firewall` | `false` | Use in-memory mock firewall driver (no kernel/firewall modifications; useful for testing) |
| `--version` / `-V` | — | Print version (`netmon-daemon 0.1.0`) |
| `--help` / `-h` | — | Print help |

Logging uses `RUST_LOG` (defaults to `info`).

---

## 4. End-to-End Enrollment Examples

Generate a Setup Key (`nm_sk_*`) in the Admin portal under **Setup Keys** first.

### Option A: Read Setup Key from `stdin` (Recommended)

```bash
printf '%s' 'nm_sk_xxxxxxxxxxxx' | sudo netmon-cli up \
  --server https://192.0.2.10 \
  --setup-key-stdin \
  --name "Media Server" \
  --lan-ip 192.0.2.50 \
  --netbird-ip 100.64.0.50 \
  --protected-ip 192.0.2.1 \
  --protected-ip 198.51.100.25
```

### Option B: Read Setup Key from a Restricted File

```bash
install -m 0600 /dev/null /tmp/netmon.key
# Write your key into /tmp/netmon.key, then:
sudo netmon-cli up \
  --server https://192.0.2.10 \
  --setup-key-file /tmp/netmon.key \
  --name "Proxmox Node 01" \
  --lan-ip 192.0.2.20 \
  --dns-ip 192.0.2.10 \
  --protected-ip 192.0.2.1
shred -u /tmp/netmon.key 2>/dev/null || rm -f /tmp/netmon.key
```

### Option C: Environment Variable (`NETMON_SETUP_KEY`)

```bash
read -rsp "Setup Key: " NETMON_SETUP_KEY; echo
export NETMON_SETUP_KEY
sudo -E netmon-cli up \
  --server https://192.0.2.10 \
  --name "Backup NAS" \
  --lan-ip 192.0.2.60
unset NETMON_SETUP_KEY
```

### Verify Enrollment & Preview Rules

```bash
sudo netmon-cli status
sudo netmon-cli policy --summary
netmon-cli firewall-preview --dns-ip 192.0.2.10 --protected-ip 192.0.2.1 --os linux
```

### Enroll Without Touching Firewall (Dry-Run / Staging)

```bash
printf '%s' 'nm_sk_xxxxxxxxxxxx' | sudo netmon-cli up \
  --server https://192.0.2.10 \
  --setup-key-stdin \
  --name "Staging LXC" \
  --no-firewall
```

---

## 5. Remote Admin Commands (Over WebSocket)

Once `netmon-daemon` is running, it maintains a persistent WebSocket connection authenticated with the device token (`nm_dt_*`). Administrators can push instant actions from the Admin portal:

| Event | Effect on Server |
| --- | --- |
| `command.sync_policy` | Immediately fetches `/api/v1/cli/policy`, resolves dynamic protected & DoH hostnames, and applies (or rolls back) firewall rules. |
| `command.set_enforcement` | Payload `{ "enabled": true \| false }`. Immediately toggles anti-bypass firewall enforcement on or off without restarting the daemon. |
| `command.revoke` | Immediately rolls back OS firewall rules, deletes `credentials.json` (and `ipc.token` on Windows), marks the daemon revoked, and shuts down `netmon-daemon`. |
| `mode.changed` | Updates effective `masterMode` and triggers a policy re-sync. |

For defense in depth, `netmon-daemon` ignores any targeted `command.*` envelope whose `deviceId` does not match its own enrolled device ID.

---

## 6. Security Notes

- **Secret File Permissions**:
  - **Unix (Linux/macOS)**: Config directory is tightened to **`0700`**, and `credentials.json` is atomically created via temp file (`O_CREAT | O_EXCL`) with mode **`0600`** before rename.
  - **Windows**: `credentials.json` and `ipc.token` inherit no ACLs and are restricted via `icacls.exe` to `SYSTEM` (`*S-1-5-18`) and `Administrators` (`*S-1-5-32-544`) **before** any secret bytes are written.
- **IPC Authorization**:
  - **Unix**: Socket `/run/netmon/daemon.sock` is mode `0660` inside a `0750` non-world-writable directory. Mutating commands (`syncPolicy`, `setEnforcement`, `shutdown`) require `peer_cred().uid()` to be `root` (`0`) or the daemon UID; `status` is read-only.
  - **Windows**: Named pipe `\\.\pipe\NetworkMonitorDaemon` rejects remote clients and requires a per-boot 256-bit random `ipc.token` (constant-time verified) for mutating commands.
- **Anti-Lockout (`--protected-ip`)**: Always pass your NetBird management VPS IP, local gateway, and any critical control-plane IPs via `--protected-ip` so DNS Lock and DoH block rules never sever VPN/remote management access. Loopback (`lo` / `127.0.0.1` / `::1`) and your configured DNS server IP are always exempted automatically.
- **TLS / HTTPS Enforcement**: `ApiClient` refuses plaintext `http://` to non-loopback hosts unless `--allow-insecure-http` is explicitly passed on `up` or `netmon-daemon`. (`status` and `policy` strictly enforce HTTPS for non-loopback URLs.) Trust Caddy's local root CA on Linux/macOS/Windows before enrolling.
- **Avoid `--setup-key` on shared hosts**: Command-line arguments are visible in `ps` and shell history. Prefer `--setup-key-stdin`, `--setup-key-file`, or `NETMON_SETUP_KEY`.

---

## 7. Recovery & Manual Firewall Rollback

If the server is unreachable or you need to remove NetworkMonitor firewall rules immediately:

### Preferred Method

```bash
sudo netmon-cli down
```

This rolls back the OS firewall rules and deletes `credentials.json`.

### Manual Emergency Rollback by OS

- **Linux (`nftables`)**:
  NetworkMonitor only writes to its own dedicated `table inet netmon`, leaving all other host rules untouched.
  ```bash
  # Stop daemon and remove the netmon table
  sudo systemctl stop netmon-daemon
  sudo nft delete table inet netmon
  ```
  Verify removal with `sudo nft list tables`.

- **macOS (`pf`)**:
  ```bash
  sudo launchctl unload -w /Library/LaunchDaemons/com.networkmonitor.daemon.plist
  sudo pfctl -a com.networkmonitor -F all
  sudo rm -f /etc/pf.anchors/com.networkmonitor
  ```
  Optionally remove the `com.networkmonitor` anchor lines from `/etc/pf.conf` and run `sudo pfctl -f /etc/pf.conf`.

- **Windows (PowerShell as Administrator)**:
  ```powershell
  Stop-Service NetworkMonitorDaemon -ErrorAction SilentlyContinue
  Get-NetFirewallRule -DisplayName 'NetworkMonitor-*' -ErrorAction SilentlyContinue | Remove-NetFirewallRule -ErrorAction SilentlyContinue
  ```
