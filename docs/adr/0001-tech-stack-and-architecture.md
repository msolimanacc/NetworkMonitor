# ADR 0001 — Tech Stack & Overall Architecture

- **Status:** Accepted
- **Date:** 2026-12-19

## Context

The user wants to monitor and control all home internet traffic—including home Wi-Fi/LAN devices behind a closed consumer VDSL router (**consumer router** at `192.0.2.1`), remote phones/tablets on **4G/5G** (Android, old Android, iOS, iPadOS), desktop computers (Windows, macOS, Linux), and headless home Linux servers—using a strict **block-by-default** model. The user already operates a **Proxmox VE (PVE)** host and a self-hosted **NetBird** mesh VPN server on a VPS.

## Decisions

### 1. Network Topology: DNS Gatekeeper + Self-Hosted NetBird Mesh (No Router Rewiring)
- Keep the Router DHCP as the VDSL modem/router/Wi-Fi AP and point its DHCP Primary DNS to the Proxmox LXC's static IP.
- Run a NetBird peer container in the same Proxmox LXC `docker-compose.yml` so remote devices on 4G/5G connect over WireGuard/NetBird to the LXC without router port-forwarding or ISP CGNAT issues.
- Run `netmon-server` with `network_mode: host` so the DNS server observes every device's real `192.0.2.x` LAN IP and `100.x.y.z` NetBird IP rather than a Docker bridge NAT address (`172.x.0.1`).

### 2. Server Stack: `.NET 11` (`net11.0`) with ASP.NET Core MVC
- **Chosen over Rust for the server control plane** because the Linux kernel / DNS gatekeeper handles lightweight packet parsing, and `.NET 11` MVC provides rapid development of a rich real-time Admin dashboard, strong typing, mature EF Core 11 + Npgsql tooling, and easy maintenance.
- **UI:** Server-rendered Razor MVC + Bootstrap 5 (dark-mode firewall dashboard) + Chart.js + native WebSockets—zero Node.js build pipeline required.
- **MVC Portal is Admin-only:** Standard users manage their own devices via the desktop/mobile client apps.

### 3. Database: PostgreSQL 17 (in Docker Compose)
- **Chosen over SQLite** to support multi-month traffic analytics, concurrent writes, external SQL inspection, and strong indexing via `Npgsql.EntityFrameworkCore.PostgreSQL 11.0.0`.
- Active DNS rules are kept in an immutable, lock-free in-memory `PolicySnapshot` so DNS queries stay sub-millisecond and never block on database I/O.
- Query logs are buffered via a bounded `Channel<DnsQueryLog>` and batch-flushed to PostgreSQL with automatic retention pruning (default 30 days).

### 4. Reverse Proxy: Caddy 2
- Runs in Docker Compose with `network_mode: host`, forwarding `:80` (or `:443` with automatic Let's Encrypt HTTPS when a domain is configured) to `127.0.0.1:8080` with native WebSocket support.

### 5. Desktop & Server Clients (Phase 2): Rust 4-Crate Workspace
- Chosen for native anti-bypass enforcement (`nftables` on Linux, WFP on Windows, `pf` on macOS), minimal RAM/CPU footprint, and zero runtime dependencies:
  - `netmon-core` — shared models, API/WebSocket client, config.
  - `netmon-daemon` — privileged background firewall service (DNS Lock + Anti-DoH/DoT).
  - `netmon-cli` — NetBird-style headless CLI for Linux servers (`up --setup-key`, `status`, `policy`, `down`).
  - `netmon-ui` — lightweight native `egui` + system tray UI for Windows, macOS, and Linux desktops.

### 6. Mobile & Tablet Clients (Phase 3): Flutter + Official NetBird App
- **Flutter chosen over .NET MAUI** because Flutter compiles to native ARM with a smaller binary, lower RAM footprint, faster cold start on older/low-RAM Android phones and iPads, and broader support for older OS versions (Android 7+/API 24+, iOS/iPadOS 13+).
- **Official NetBird client owns the VPN tunnel; Flutter is an ultra-lightweight control app.** Android and iOS allow only one active VPN tunnel at a time, and iOS enforces a strict 15–50 MB RAM limit on `NEPacketTunnelProvider` extensions. Separating the VPN tunnel avoids conflicts and crashes on older devices.

## Consequences

- **Positive:** Zero router rewiring, works seamlessly on 4G/5G even behind ISP CGNAT, sub-ms DNS enforcement, clean separation between server control plane, OS firewall enforcement, and mobile UX.
- **Trade-off:** LAN-only devices without a Rust/NetBird client (e.g., Smart TVs, guests) are protected by DHCP DNS only; full anti-bypass on laptops/servers requires installing the Phase 2 Rust daemon/CLI, and on phones/tablets requires enabling Android/iOS Always-on VPN with the NetBird app.
