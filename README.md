# NetworkMonitor

Self-hosted, **default-deny home internet firewall and traffic monitoring platform** built to control home LAN devices, remote devices (4G/5G via self-hosted **NetBird** mesh VPN), and home Linux servers from one central **.NET 11 ASP.NET Core MVC** admin server running in **Docker Compose** on a **Proxmox VE LXC**.

> **Block Everything by Default:** No domain or website resolves until explicitly allowed by an Admin rule, a Service Preset, or a logged-in client with permission.

## Platform Architecture (3 Phases)

| Phase | Component | Stack | Status |
|---|---|---|---|
| **Phase 1** | Central Server, Admin-Only MVC Portal, Default-Deny DNS Gatekeeper (`:53`), Client REST/JWT/WebSocket API, CLI Setup-Key Management & Docker Compose Stack | `.NET 11` (`net11.0`), ASP.NET Core MVC, PostgreSQL 17, Caddy, NetBird | **Implemented** |
| **Phase 2** | Desktop Anti-Bypass Agent & Headless Server CLI (`netmon-core`, `netmon-daemon`, `netmon-cli`, `netmon-ui`) | Rust (`nftables` / WFP / `pf` + `egui` tray UI) | **Implemented** *(18/18 headless tests + live `.NET 11` E2E verified; `netmon-ui` ready for desktop/CI build)* |
| **Phase 3** | Ultra-Lightweight Mobile & Tablet Control App (Android 7+, iOS 13+, iPadOS 13+) paired with official NetBird Always-on VPN | Flutter 3.50.3 (Dart 3.14.3) | **Implemented** *(`flutter analyze`: 0 issues, 11/11 tests passed; Android/iOS CI/Xcode build ready)* |

## Key Features (Phase 1)

- **Default-Deny DNS Gatekeeper (`:53` UDP/TCP)** with lock-free in-memory policy snapshot, wildcard (`*.example.com`) & exact domain matching, timed allows (`15m`, `1h`, `24h`, forever), `0.0.0.0`/`::` or `NXDOMAIN` responses with short `5s` TTL (stops secondary-DNS fallback), and built-in DoH canary blocking.
- **8-Tier Hierarchical Policy Precedence:** System Anti-Lockout → Master Mode (`Strict` / `MonitorOnly` / `Lockdown`) → Admin Global Hard-Block → Admin Global Hard-Allow → Device Override / Timed Maintenance Bypass → Built-in DoH Canary Block → Per-Device & Per-User Rules (`Deny > Allow`) → Default Deny.
- **Built-in Service Presets** for home apps (`youtube`, `whatsapp`, `netflix`, `github`, `microsoft`, `apple`, `google-core`, `telegram`, `zoom`, `spotify`) and Linux servers (`debian-ubuntu-apt`, `docker-hub`, `proxmox-updates`, `ntp-time`, `cloudflare`).
- **Admin-Only Dark-Mode MVC Portal** with live WebSocket feed, one-click Allow/Hard-Block, Chart.js top blocked domains, device/user management, approval request queue, filterable PostgreSQL logs, and optional **NetBird Management API** peer sync.
- **NetBird-Style CLI Server Management:** Generate one-off or reusable Setup Keys (`nm_sk_*`), enroll headless home servers via `POST /api/v1/cli/enroll` (receiving revocable `nm_dt_*` machine tokens), monitor online/firewall health, and push instant remote commands (`sync_policy`, `set_enforcement`, `revoke`) over WebSocket.
- **Upstream DoH Resolution** (`https://1.1.1.1/dns-query`, `https://9.9.9.9/dns-query` by IP) with validated UDP fallback and bounded TTL response cache.
- **Docker Compose Deployment** designed for any Linux server or container host (`postgres:17.5-alpine`, `netmon-server`, `caddy:2.9-alpine`, `netbirdio/netbird:0.85.2`) using `network_mode: host` so every real LAN IP (e.g., `192.0.2.x`) and NetBird IP (`100.x.y.z`) is preserved.

## Quick Start (Docker Compose)

```bash
cp .env.example .env
# Edit .env with strong passwords, JWT secret, and optional NetBird setup key
docker compose pull && docker compose up -d
```

The `netmon-server` image is automatically built and published to GitHub Container Registry (`ghcr.io/msolimanacc/networkmonitor-server:latest`) on every push or merge to `master`. Pin a specific release tag (e.g., `:0.1.0` or `:sha-<commit>`) via `NETMON_SERVER_IMAGE` in `.env`.

Then open `https://<LXC-IP>` (trusting Caddy's exported local root CA from `/data/caddy/pki/authorities/local/root.crt`) and log in with your configured Admin credentials.

For complete Docker Compose, router DHCP, NetBird, and reverse proxy setup instructions, see [docs/deployment.md](docs/deployment.md).

## Documentation

All architecture decisions, database schema, API contracts, client guides, and packaging docs live in [`docs/`](docs/README.md):

- [Desktop Client Guide (Linux / macOS / Windows)](docs/desktop-client-guide.md) — Installers (`.deb`, `.rpm`, `.AppImage`, `.dmg`, `.pkg`, `.msi`, `.exe`), usage, tray badges, and troubleshooting
- [Headless CLI & Server Guide (`netmon-cli` / `netmon-daemon`)](docs/cli-server-guide.md) — Static musl/DEB/RPM/MSI/PKG setup, flags, secret-safe enrollment, remote commands, and rollback
- [Building, Packaging & Releasing Clients](docs/building-and-packaging.md) — Local Docker packager (`packaging/build-all.sh`), macOS universal builds, APT/RPM repos, Homebrew, and GitHub Actions CI
- [Deployment Guide (Docker Compose, Router DHCP, NetBird & Reverse Proxy)](docs/deployment.md)
