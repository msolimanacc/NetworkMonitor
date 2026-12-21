# NetworkMonitor Rust Desktop Agent & Headless Server CLI

Multi-platform Cargo workspace (`agent-rust/`) providing a shared core library, privileged anti-bypass firewall daemon, headless Linux server CLI, and native `eframe`/`egui` desktop NOC app.

## Workspace Crates

| Crate | Binary / Lib | Purpose |
| --- | --- | --- |
| `netmon-core` | lib | Shared `camelCase` REST/WS DTOs, persistent `0600` credentials/config, `reqwest` (`rustls`) API client, `tokio-tungstenite` WS client with exponential backoff, JSON-lines local IPC. |
| `netmon-daemon` | lib + bin | Privileged DNS Lock & Anti-DoH/DoT firewall drivers (`nftables`, Windows WFP script, macOS `pf` anchor), 30s heartbeat loop, WS command listener (`sync_policy`, `set_enforcement`, `revoke`), local IPC server. |
| `netmon-cli` | bin | Zero-GUI/X11/Wayland CLI for headless Linux home servers (Proxmox, LXC, Raspberry Pi, NAS). |
| `netmon-ui` | bin | Native dark-mode `eframe`/`egui` desktop window with system tray abstraction, live feed (200-item cap), 1-click Allow/Request Approval, devices, rules & presets. |

## Documentation & Packaging

- [Desktop Client Guide](../docs/desktop-client-guide.md) — Installers, usage, Live Feed, tray states, and troubleshooting
- [Headless CLI & Server Guide](../docs/cli-server-guide.md) — Full command/flag reference, enrollment, remote commands, security & rollback
- [Building, Packaging & Releasing](../docs/building-and-packaging.md) — Run `bash packaging/build-all.sh` to build Linux (`.deb`, `.rpm`, `.AppImage`, `.tar.gz`, static musl, APT/RPM repos) and Windows (`.exe`, `.msi`, `.zip`) packages; see `.github/workflows/release-clients.yml` for macOS universal builds

## Docker Build & Verification

Build the reusable Docker builder image once:

```bash
docker build -f agent-rust/Dockerfile.build -t netmon-rust-builder agent-rust
```

Run tests, clippy, and release build with a persistent Cargo registry cache:

```bash
docker run --rm \
  -v "$(pwd)/agent-rust:/work" \
  -v netmon_cargo_cache:/usr/local/cargo/registry \
  -w /work \
  netmon-rust-builder \
  sh -c 'cargo test --workspace && cargo clippy --workspace --all-targets -- -D warnings && cargo build --workspace --release'
```

Release binaries are written to:
- `agent-rust/target/release/netmon-daemon`
- `agent-rust/target/release/netmon-cli`
- `agent-rust/target/release/netmon-ui`

## Headless Server CLI (`netmon-cli`)

```bash
# Enroll a server using a Setup Key created on the Admin /SetupKeys page
sudo netmon-cli up \
  --server http://192.0.2.10:8080 \
  --setup-key nm_sk_xxxxxxxx \
  --name "Media Server" \
  --lan-ip 192.0.2.50 \
  --netbird-ip 100.64.0.50

# Preview OS firewall rules without modifying host state
netmon-cli firewall-preview --dns-ip 192.0.2.10 --os linux
netmon-cli firewall-preview --dns-ip 192.0.2.10 --os windows
netmon-cli firewall-preview --dns-ip 192.0.2.10 --os macos

# Check saved enrollment, server health, and active policy summary
netmon-cli status

# Dump live policy JSON (or add --summary for human-readable summary)
netmon-cli policy

# Roll back firewall rules and remove local credentials
sudo netmon-cli down
```

Use `--no-firewall` with `up` to enroll and test without applying OS firewall rules, and `--config-dir <PATH>` to store `credentials.json` (mode `0600` on Unix) in a custom directory instead of `/etc/netmon`.

## Daemon Installation

### Linux (`systemd`)

```bash
sudo install -m 0755 target/release/netmon-daemon /usr/local/bin/netmon-daemon
sudo install -m 0755 target/release/netmon-cli /usr/local/bin/netmon-cli
sudo install -m 0644 deploy/netmon-daemon.service /etc/systemd/system/netmon-daemon.service
sudo systemctl daemon-reload
sudo systemctl enable --now netmon-daemon
```

### macOS (`launchd`)

```bash
sudo install -m 0755 target/release/netmon-daemon /usr/local/bin/netmon-daemon
sudo install -m 0644 deploy/com.networkmonitor.daemon.plist /Library/LaunchDaemons/com.networkmonitor.daemon.plist
sudo launchctl load -w /Library/LaunchDaemons/com.networkmonitor.daemon.plist
```

### Windows

Run `netmon-daemon.exe` as an elevated background service (`SYSTEM`). Firewall rules are generated for Windows Defender Firewall / WFP (`netsh advfirewall` script previewable via `netmon-cli firewall-preview --os windows`).

## Desktop App (`netmon-ui`)

```bash
./target/release/netmon-ui
```

Features:
- Dark-mode NOC interface connected to `/api/v1/*` and `/ws/events`
- Live traffic stream capped at 200 entries with 1-click **Allow (15m / 1h / Forever)** or **Request Approval** when `canSelfApprove = false`
- Devices view with daemon lock status via local IPC (`/run/netmon/daemon.sock` on Unix, `127.0.0.1:47621` TCP loopback fallback on Windows)
- Rules & built-in service preset toggles
- Headless-safe system tray abstraction
