# NetworkMonitor

[![Release](https://img.shields.io/badge/release-v0.1.0-blue)](https://github.com/msolimanacc/NetworkMonitor/releases)
[![Platforms](https://img.shields.io/badge/platforms-Linux%20%7C%20macOS%20%7C%20Windows%20%7C%20Android%20%7C%20iOS-informational)](#architecture--components)
[![License](https://img.shields.io/badge/license-PolyForm%20Noncommercial%201.0.0-orange)](LICENSE)

## What is NetworkMonitor?

**NetworkMonitor** is a self-hosted, **default-deny home internet firewall and DNS traffic monitoring platform**. It lets you monitor, approve, and block internet access across all of your devices from one central dashboard:

- **Home LAN devices** (behind your consumer router)
- **Remote phones & tablets** on 4G/5G via self-hosted **NetBird** mesh VPN
- **Desktop computers** (Linux, macOS, Windows) with anti-bypass DNS enforcement
- **Headless servers & containers** (Proxmox VE, Debian/Ubuntu, Fedora/RHEL, Alpine, Windows Server)

> **Block Everything by Default:** No domain resolves until explicitly allowed by an Admin rule, a built-in Service Preset, or a permitted user. Every unauthorized lookup is blocked immediately with a short `5s` TTL so devices cannot silently fall back to secondary DNS.

> **License Notice:** Free for **personal and non-commercial use only** under the [PolyForm Noncommercial License 1.0.0](LICENSE). Commercial use is not permitted without a separate license.

---

## Features

### Central Server & Default-Deny DNS Gatekeeper (`.NET 11` + `PostgreSQL 17`)

- **Default-Deny DNS Gatekeeper (`:53` UDP/TCP):** Lock-free in-memory policy snapshot, exact & wildcard (`*.example.com`) domain matching, timed allows (`15m`, `1h`, `24h`, or permanent), `0.0.0.0`/`::` or `NXDOMAIN` block responses (`5s` TTL), and built-in DoH canary blocking.
- **8-Tier Hierarchical Policy Precedence:**
  1. System Anti-Lockout (keeps your server & VPN reachable)
  2. Master Mode (`Strict` / `MonitorOnly` / `Lockdown`)
  3. Admin Global Hard-Block
  4. Admin Global Hard-Allow
  5. Device Override / Timed Maintenance Bypass
  6. Built-in DoH Canary Block
  7. Per-Device & Per-User Rules (`Deny > Allow`)
  8. Default Deny
- **Built-in Service Presets:** One-click domain bundles for home apps (`youtube`, `whatsapp`, `netflix`, `github`, `microsoft`, `apple`, `google-core`, `telegram`, `zoom`, `spotify`) and Linux servers (`debian-ubuntu-apt`, `docker-hub`, `proxmox-updates`, `ntp-time`, `cloudflare`).
- **Admin-Only Dark-Mode Web Portal:** Live WebSocket DNS query stream, one-click Allow / Hard-Block, Chart.js top blocked domains analytics, user & device management, approval request queue, filterable PostgreSQL audit logs, and optional **NetBird Management API** peer auto-sync.
- **Upstream DoH & Validated UDP Fallback:** Resolves approved queries over DNS-over-HTTPS (`https://1.1.1.1/dns-query`, `https://9.9.9.9/dns-query`) by IP with validated UDP fallback and bounded TTL caching.
- **Docker Compose Deployment:** Multi-service stack (`postgres:17.5-alpine`, `netmon-server`, `caddy:2.9-alpine`, `netbirdio/netbird:0.85.2`) using `network_mode: host` so real LAN and NetBird (`100.x.y.z`) client IPs are preserved.

### Desktop Anti-Bypass Agent & Headless Server CLI (`Rust`)

- **`netmon-ui` Desktop App:** Dark NOC `egui` interface for Linux, macOS, and Windows with live DNS feed, device scope switching, rules & presets management, and a real-time system tray status badge (**Green** = Connected & DNS Locked, **Amber** = Monitor / Bypass, **Red** = Lockdown / Disconnected).
- **`netmon-daemon` Anti-Bypass Daemon:** Privileged background daemon enforcing outbound DNS lock and blocking DoT (`:853`) and known DoH IPs (`:443`) using native OS firewalls (`nftables` on Linux, Windows Firewall / WFP on Windows, `pf` on macOS). Sends 30s heartbeats and handles instant WebSocket remote commands (`sync_policy`, `set_enforcement`, `revoke`).
- **`netmon-cli` Headless Server CLI:** Zero-GUI-dependency enrollment tool modeled after NetBird — enroll servers with one-off or reusable Setup Keys (`nm_sk_*`), receive revocable device tokens (`nm_dt_*`), preview firewall rules, inspect live policy, and roll back cleanly with `netmon-cli down`.

### Mobile & Tablet Control App (`Flutter`)

- **Ultra-Lightweight Client:** Targets **Android 7.0+ (API 24+)**, **iOS 13+**, and **iPadOS 13+** with zero Firebase/FCM dependency.
- **Adaptive & Efficient:** Phone `BottomNavigationBar` / tablet `NavigationRail` split-pane layout, capped 200-item in-memory live feed, and lifecycle-aware WebSocket pausing to save battery.
- **Pairs with Official NetBird Always-on VPN:** Avoids OS single-VPN limitations and iOS packet-tunnel RAM limits while keeping 4G/5G devices locked to your NetworkMonitor DNS server.

---

## Architecture & Components

| Phase | Component | Stack | Directory |
| --- | --- | --- | --- |
| **Phase 1** | Central Server, Admin MVC Portal, DNS Gatekeeper (`:53`), REST/JWT/WebSocket API, Docker Compose stack | `.NET 11` (`net11.0`), ASP.NET Core MVC, PostgreSQL 17, Caddy, NetBird | [`server/`](server/), [`deploy/`](deploy/) |
| **Phase 2** | Desktop UI, Anti-Bypass Daemon & Headless Server CLI (`netmon-core`, `netmon-daemon`, `netmon-cli`, `netmon-ui`) | Rust (`nftables` / Windows Firewall / `pf`, `egui`) | [`agent-rust/`](agent-rust/), [`packaging/`](packaging/) |
| **Phase 3** | Lightweight Mobile & Tablet Control App (Android 7+, iOS 13+, iPadOS 13+) | Flutter 3 / Dart 3 | [`mobile-flutter/`](mobile-flutter/) |

---

## Installation

### A. Central Server (Docker Compose + GHCR)

1. **Free host port 53** (if `systemd-resolved` is bound to `127.0.0.53:53`):
   ```bash
   sudo sed -i 's/^#*DNSStubListener=.*/DNSStubListener=no/' /etc/systemd/resolved.conf
   sudo systemctl restart systemd-resolved
   sudo ln -sf /run/systemd/resolve/resolv.conf /etc/resolv.conf
   ```

2. **Clone and start the stack:**
   ```bash
   git clone https://github.com/msolimanacc/NetworkMonitor.git
   cd NetworkMonitor
   cp .env.example .env
   # Edit .env with strong passwords, JWT secret (32+ chars), LAN/domain values, and optional NetBird setup key
   docker compose pull && docker compose up -d
   ```

The multi-arch (`linux/amd64`, `linux/arm64`) `netmon-server` container image is built and published automatically to `ghcr.io/msolimanacc/networkmonitor-server:latest` on every push or merge to `master`. Pin a specific version (e.g., `:0.1.0` or `:sha-<commit>`) via `NETMON_SERVER_IMAGE` in `.env`.

> **Security:** If deploying with Caddy's internal CA (default for LAN / NetBird IPs), export `root.crt` once with `docker compose cp caddy:/data/caddy/pki/authorities/local/root.crt ./netmon-root-ca.crt` and trust it on your client devices. See [docs/deployment.md](docs/deployment.md) for firewall rules and external reverse proxy (TLS termination) setup.

### B. Desktop Client (`netmon-ui`, `netmon-daemon`, `netmon-cli`)

Download pre-built installers and checksums (`SHA256SUMS.txt`) from [GitHub Releases (`v0.1.0`)](https://github.com/msolimanacc/NetworkMonitor/releases).

- **Linux (Debian / Ubuntu):**
  ```bash
  sudo apt update && sudo apt install ./networkmonitor-desktop_0.1.0_amd64.deb
  ```
- **Linux (Fedora / RHEL / Rocky / Alma):**
  ```bash
  sudo dnf install ./networkmonitor-desktop-0.1.0-1.x86_64.rpm
  ```
- **Linux (Arch / Portable AppImage):**
  ```bash
  chmod +x NetworkMonitor-0.1.0-x86_64.AppImage
  ./NetworkMonitor-0.1.0-x86_64.AppImage
  ```
- **Linux (Generic Tarball / Universal Installer):**
  ```bash
  tar -xzf networkmonitor-desktop-0.1.0-linux-x86_64.tar.gz && cd networkmonitor-desktop-0.1.0-linux-x86_64 && sudo ./install.sh
  # Or from repo checkout:
  sudo ./packaging/linux/install.sh --desktop
  ```
- **macOS (12+, Universal `arm64` + `x86_64`):**
  Open `NetworkMonitor-0.1.0-macos-universal.dmg` and drag **NetworkMonitor.app** to `/Applications`, or install via `.pkg` / Homebrew Cask:
  ```bash
  sudo installer -pkg NetworkMonitor-Desktop-0.1.0-macos-universal.pkg -target /
  # Or Homebrew Cask:
  brew install --cask packaging/homebrew/networkmonitor.rb
  ```
  *(If Gatekeeper blocks an unsigned build: `xattr -dr com.apple.quarantine /Applications/NetworkMonitor.app`.)*
- **Windows 10 / 11 (`x64`):**
  Run `NetworkMonitor-Desktop-Setup-0.1.0-x64.exe` (interactive NSIS setup), install silently via MSI, or extract the portable `.zip`:
  ```powershell
  msiexec /i NetworkMonitor-Desktop-0.1.0-x64.msi /qn /norestart
  ```

### C. Headless Server CLI & Daemon (`netmon-cli` + `netmon-daemon`)

Zero GUI/X11/Wayland dependencies — designed for Proxmox VE, LXCs, VMs, Alpine Linux, Windows Server, and headless Macs.

- **Debian / Ubuntu / Proxmox:**
  ```bash
  sudo apt update && sudo apt install -y nftables ./networkmonitor-cli_0.1.0_amd64.deb
  ```
- **Fedora / RHEL / Rocky / Alma:**
  ```bash
  sudo dnf install -y nftables ./networkmonitor-cli-0.1.0-1.x86_64.rpm
  ```
- **Alpine / Static musl (`.tar.gz`):**
  ```bash
  tar -xzf networkmonitor-cli-0.1.0-linux-x86_64-musl.tar.gz
  cd networkmonitor-cli-0.1.0-linux-x86_64-musl && sudo ./install-cli.sh
  ```
- **Windows Server (`x64`):**
  ```powershell
  msiexec /i NetworkMonitor-CLI-0.1.0-x64.msi /qn /norestart
  ```
- **macOS (Universal):**
  ```bash
  sudo installer -pkg NetworkMonitor-CLI-0.1.0-macos-universal.pkg -target /
  # Or Homebrew Formula:
  brew install packaging/homebrew/networkmonitor-cli.rb
  ```

### D. Mobile & Tablet App (Android / iOS / iPadOS)

1. Install the official **NetBird** app on your phone/tablet, sign in to your NetBird server, and enable **Always-on VPN** (Android) or **Connect On Demand** (iOS/iPadOS).
2. Point your NetBird DNS nameserver group to your NetworkMonitor server IP on UDP port `53`.
3. Build and install the Flutter control app following [mobile-flutter/README.md](mobile-flutter/README.md).

---

## How to Use

### 1. Route Network DNS to NetworkMonitor

- **Home LAN:** In your router's DHCP settings, set **Primary DNS** to your NetworkMonitor server's static IP and leave **Secondary DNS blank** (otherwise devices bypass default-deny).
- **Remote 4G/5G Devices (NetBird):** In NetBird Admin → **DNS → Nameservers**, add a nameserver group pointing all domains to your server's NetBird IP (`100.x.y.z:53`). Add your NetBird management domain to **Protected Domains** to prevent lockout.

### 2. Admin Portal Workflow

1. Open `https://<SERVER_IP>` (or your configured HTTPS domain) and log in with `ADMIN_USERNAME` / `ADMIN_PASSWORD` from `.env`.
2. Choose your **Master Mode** (`Strict` default-deny, `MonitorOnly` log without blocking, or `Lockdown` block everything).
3. Watch real-time DNS requests on the **Live Feed** and click **Allow** (`15m`, `1h`, `24h`, forever) or **Hard-Block** in one click.
4. Enable **Service Presets** per user or device, manage accounts (`canSelfApprove`), and review pending approval requests.

### 3. Desktop App (`netmon-ui`)

1. Trust Caddy's exported local root CA certificate on your desktop (see [Desktop Client Guide](docs/desktop-client-guide.md#31-trusting-caddys-local-root-ca-internal-https)).
2. Launch **NetworkMonitor**, enter your `https://` server URL, and sign in.
3. Use the **Live Feed**, **Devices**, **Rules & Presets**, and **Settings** tabs to monitor traffic and manage rules.
4. Check the tray/top-bar indicator: **Green** = Connected & DNS Locked, **Amber** = Monitor Mode or daemon unreachable/bypass, **Red** = Lockdown or Disconnected.

### 4. Enrolling & Managing Headless Servers (`netmon-cli`)

1. In the Admin portal, open **Setup Keys** (`/SetupKeys`) and generate a one-off or reusable Setup Key (`nm_sk_*`).
2. Enroll the target server safely via `stdin` (avoids leaking the key in `ps` or shell history):
   ```bash
   printf '%s' 'nm_sk_xxxxxxxxxxxx' | sudo netmon-cli up \
     --server https://<SERVER_IP> \
     --setup-key-stdin \
     --name "Media Server" \
     --protected-ip <GATEWAY_IP>
   ```
3. Enable the background daemon (Linux systemd):
   ```bash
   sudo systemctl enable --now netmon-daemon
   ```
4. Inspect status, live policy, or preview firewall rules anytime:
   ```bash
   sudo netmon-cli status
   sudo netmon-cli policy --summary
   netmon-cli firewall-preview --dns-ip <SERVER_IP> --protected-ip <GATEWAY_IP> --os linux
   ```
5. Roll back firewall rules and remove saved credentials cleanly:
   ```bash
   sudo netmon-cli down
   ```

---

## Documentation

| Category | Guide |
| --- | --- |
| **Index** | [Documentation Index](docs/README.md) |
| **Operations** | [Deployment Guide (Docker Compose, Router DHCP, NetBird & Reverse Proxy)](docs/deployment.md) |
| **Desktop** | [Desktop Client Guide (Linux / macOS / Windows)](docs/desktop-client-guide.md) |
| **Servers / CLI** | [Headless CLI & Server Guide (`netmon-cli` / `netmon-daemon`)](docs/cli-server-guide.md) |
| **Mobile** | [Mobile & Tablet App Guide (Flutter)](mobile-flutter/README.md) |
| **Packaging & CI** | [Building, Packaging & Releasing Clients](docs/building-and-packaging.md) |
| **API** | [REST & WebSocket API Contract](docs/api-contract.md) |
| **Database** | [PostgreSQL 17 Database Schema](docs/database-schema.md) |
| **Blueprints** | [Phase 2 — Rust Desktop Agent & CLI](docs/phase2-rust-desktop-agent.md) · [Phase 3 — Flutter Mobile & Tablet App](docs/phase3-flutter-mobile-app.md) |
| **ADRs** | [ADR 0001 — Tech Stack & Architecture](docs/adr/0001-tech-stack-and-architecture.md) · [ADR 0002 — Policy Precedence & DNS Gatekeeper](docs/adr/0002-policy-precedence-and-dns-gatekeeper.md) · [ADR 0003 — Client–Server Protocol & Auth Model](docs/adr/0003-client-server-protocol.md) |

---

## License

This project is licensed under the **[PolyForm Noncommercial License 1.0.0](LICENSE)**.

- **Free for personal and non-commercial use** (home networks, personal servers, learning, research, and hobby projects).
- **Not free for commercial use:** Commercial, business, enterprise, resale, or paid-service use is **prohibited** without obtaining a separate commercial license from the author (Mohamed Soliman — [github.com/msolimanacc/NetworkMonitor](https://github.com/msolimanacc/NetworkMonitor)).
