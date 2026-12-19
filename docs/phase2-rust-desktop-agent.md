# Phase 2 Blueprint — Rust Desktop Agent & Headless Server CLI

Location (planned): `agent-rust/`

A single **Rust Cargo workspace** producing tiny, zero-runtime native binaries for **Windows, macOS, and Linux** desktops plus **headless Linux home servers** (Proxmox VMs, LXCs, Raspberry Pi, NAS).

## Workspace Crates

```text
agent-rust/
├── Cargo.toml
└── crates/
    ├── netmon-core/      # Shared DTOs, REST client, WebSocket client, OS config storage
    ├── netmon-daemon/    # Privileged background service enforcing DNS Lock + Anti-DoH/DoT
    ├── netmon-cli/       # Headless server CLI (zero GUI/X11/Wayland deps, static binary)
    └── netmon-ui/        # Native egui + system tray desktop app (Windows / macOS / Linux)
```

## 1. Anti-Bypass Firewall (`netmon-daemon`)

Runs with system privileges (`systemd` on Linux, Windows Service as `SYSTEM`, `launchd` daemon on macOS) and enforces **DNS Lock + Anti-DoH/DoT** without breaking rotating CDN IPs:

- **Linux (`nftables`):** Dedicated `inet netmon` table:
  - Allows outbound UDP/TCP `53` only to the configured NetworkMonitor server IP (LAN or NetBird `100.x.y.z`) and loopback.
  - Drops all other outbound UDP/TCP `53` and `853` (DoT).
  - Drops outbound TCP/UDP `443` to known public DoH resolver IP sets (`1.1.1.1`, `1.0.0.1`, `8.8.8.8`, `8.8.4.4`, `9.9.9.9`, `149.112.112.112`, etc.).
- **Windows (WFP — Windows Filtering Platform):** Persistent sublayer blocking outbound `53`/`853` to non-server IPs and DoH resolver IPs on `443`.
- **macOS (`pf` Packet Filter):** Managed anchor `/etc/pf.anchors/com.networkmonitor` enforcing identical DNS/DoT/DoH rules.
- **Anti-Lockout Safety:** Always exempts NetBird management VPS IPs, LAN gateway ICMP/ARP/DHCP, and loopback. Automatically rolls back firewall rules on clean `down` or Admin `command.set_enforcement(false)`.
- **Local IPC:** Unprivileged `netmon-ui` talks to `netmon-daemon` via Unix domain socket (`/run/netmon/daemon.sock`, restricted group) on Linux/macOS or Named Pipe (`\\.\pipe\NetworkMonitor`) on Windows.

## 2. Headless Server CLI (`netmon-cli`)

Mirrors the NetBird CLI workflow for home servers controlled directly from the `.NET 11` Admin dashboard:

```bash
# Enroll a server using a Setup Key created at /SetupKeys
sudo netmon-cli up --server http://192.0.2.10 --setup-key nm_sk_xxxxxxxx

# Inspect status, active mode, DNS target, and firewall enforcement
netmon-cli status

# Print active rules & maintenance bypass status
netmon-cli policy

# Disable local firewall lock and disconnect
sudo netmon-cli down
```

### Runtime Behavior
- Persists `device_id` and `device_token` (`nm_dt_*`) in `/etc/netmon/credentials.json` (`chmod 600`).
- Sends `POST /api/v1/cli/heartbeat` every `30s` reporting `lanIp`, `netBirdIp`, `agentVersion`, `firewallActive`, and `dnsLocked`.
- Maintains persistent WebSocket to `/ws/events` with `X-Device-Token` header and auto-reconnect backoff:
  - `command.sync_policy` → fetches `GET /api/v1/cli/policy` and reapplies OS rules immediately.
  - `command.set_enforcement` → enables/disables local `nftables` lock.
  - `command.revoke` → deletes local credentials, tears down firewall anchor, and exits cleanly.

## 3. Desktop UI (`netmon-ui`)

- Built with **`eframe` / `egui`** + **`tray-icon`** (~12 MB native binary, zero WebView/Electron dependency).
- Features:
  - Login screen (server URL, username, password → JWT + refresh token stored in OS keychain via `keyring` crate).
  - System tray badge (Green = Connected & Locked, Amber = Monitor/Bypass, Red = Lockdown/Disconnected).
  - Live blocked-domain stream fed by `/ws/events` with 1-click **Allow (15m / 1h / Forever)** or **Request Approval** (when `canSelfApprove = false`).
  - Device override status and quick service preset toggles.
