# NetworkMonitor Documentation

Welcome to the architecture and engineering documentation for **NetworkMonitor**—a self-hosted, default-deny home internet firewall and traffic monitoring suite powered by **.NET 11**, **PostgreSQL 17**, **NetBird**, **Rust**, and **Flutter**.

## Monorepo Layout

```text
NetworkMonitor/
├── docs/                       # Architecture decisions, schemas, API contracts, runbooks
│   ├── adr/                    # Architecture Decision Records
│   ├── database-schema.md      # PostgreSQL 17 schema, indexes, retention
│   ├── api-contract.md         # REST JSON + WebSocket protocol contract
│   ├── phase2-rust-desktop-agent.md
│   ├── phase3-flutter-mobile-app.md
│   ├── desktop-client-guide.md
│   ├── cli-server-guide.md
│   ├── building-and-packaging.md
│   └── deployment.md
├── packaging/                  # Cross-platform installers, icons, Homebrew, repos
├── .github/workflows/          # Multi-OS release CI (release-clients.yml)
├── server/                     # Phase 1: .NET 11 Solution
│   ├── Dockerfile              # Multi-stage .NET 11 container image
│   ├── NetworkMonitor.Core/    # Domain, policy engine, presets, RFC 1035 DNS codec
│   ├── NetworkMonitor.Infrastructure/  # EF Core 11 + Npgsql, DNS server, DoH, NetBird sync
│   ├── NetworkMonitor.Web/     # Admin-only MVC portal, REST API, WebSocket hub
│   └── NetworkMonitor.Tests/   # xUnit unit, live UDP/TCP DNS, and API integration tests
├── deploy/
│   └── caddy/Caddyfile         # Reverse proxy config (internal-CA HTTPS or Let's Encrypt HTTPS)
├── agent-rust/                 # Phase 2: Rust 4-crate desktop agent & server CLI
├── mobile-flutter/             # Phase 3: Flutter Android / iOS / iPadOS control app
├── NetworkMonitor.slnx         # .NET 11 XML solution file
├── docker-compose.yml          # Proxmox VE LXC deployment stack
├── .env.example                # Environment variable template (never commit .env!)
└── README.md
```

## Documentation Index

### Architecture Decision Records (ADRs)
- [ADR 0001 — Tech Stack & Overall Architecture](adr/0001-tech-stack-and-architecture.md)
- [ADR 0002 — Policy Precedence & Default-Deny DNS Gatekeeper](adr/0002-policy-precedence-and-dns-gatekeeper.md)
- [ADR 0003 — Client–Server Protocol & Authentication Model](adr/0003-client-server-protocol.md)

### Technical Specifications
- [PostgreSQL 17 Database Schema](database-schema.md)
- [REST & WebSocket API Contract](api-contract.md)

### Future Phase Blueprints
- [Phase 2 — Rust Desktop Agent & Headless Server CLI](phase2-rust-desktop-agent.md)
- [Phase 3 — Flutter Mobile & Tablet Control App](phase3-flutter-mobile-app.md)

### User & Packaging Guides
- [Desktop Client Guide (Linux / macOS / Windows)](desktop-client-guide.md)
- [Headless CLI & Server Guide (`netmon-cli` / `netmon-daemon`)](cli-server-guide.md)
- [Building, Packaging & Releasing Clients](building-and-packaging.md)

### Operations
- [Deployment Guide (Docker Compose, Router DHCP, NetBird & Reverse Proxy)](deployment.md)
