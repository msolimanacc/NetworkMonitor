# ADR 0002 — Policy Precedence & Default-Deny DNS Gatekeeper

- **Status:** Accepted
- **Date:** 2026-12-19

## Context

The firewall must **block all internet traffic by default** until manually allowed, prevent silent bypass via OS secondary-DNS fallback or browser DNS-over-HTTPS (DoH), prevent accidental admin lockout, and stay fast under concurrent home + remote device load.

## Decisions

### 1. 8-Tier Policy Precedence (Highest → Lowest)

Every DNS query is evaluated strictly in this order:

| Tier | Rule | Result | Reason Code |
|---|---|---|---|
| **1** | **System Anti-Lockout** — Loopback (`127.0.0.1`, `::1`) or domains in `ProtectedDomains` (e.g., NetBird VPS FQDN) | `Allow` | `system_anti_lockout` |
| **2** | **Master Mode Override** — `Lockdown` (blocks all non-system) or `MonitorOnly` (allows & logs all) | `Deny` / `Allow` | `master_lockdown` / `master_monitor_only` |
| **3** | **Admin Global Hard-Block** — Enabled, unexpired `DnsRule` with `Scope = GlobalHardBlock` | `Deny` | `admin_hard_block` |
| **4** | **Admin Global Hard-Allow** — Enabled, unexpired `DnsRule` with `Scope = GlobalHardAllow` | `Allow` | `admin_hard_allow` |
| **5** | **Device Override Mode** — `Blocked`, `Unrestricted`, or active `MaintenanceBypassUntilUtc > UtcNow` | `Deny` / `Allow` | `device_blocked` / `device_unrestricted` / `device_maintenance_bypass` |
| **6** | **Per-Device & Per-User Rules** — Enabled, unexpired rules scoped to the querying device or its owner (`Deny` strictly beats `Allow` within this tier) | `Deny` / `Allow` | `device_or_user_deny` / `device_or_user_allow` |
| **7** | **Built-in DoH Canary Blocking** — Known browser/OS DoH & Private Relay canary domains | `Deny` | `doh_canary_blocked` |
| **8** | **Default Action** — Block everything unmatched | `Deny` | `default_deny` |

### 2. Domain Normalization & Matching
- Domains are normalized to lowercase, trimmed of whitespace, and stripped of any trailing dot (`.`).
- **`Exact`:** matches only `normalizedDomain == normalizedPattern`.
- **`Wildcard`:** matches `normalizedDomain == normalizedPattern` OR `normalizedDomain.EndsWith("." + normalizedPattern)`.
  - Example: wildcard `example.com` matches `example.com` and `sub.example.com`, **never** `notexample.com`.
- **Timed Rules:** `ExpiresAtUtc` enables `15m`, `1h`, `24h`, or permanent (`null`) rules. Expired rules are ignored immediately during evaluation (`ExpiresAtUtc > utcNow`) and periodically purged from the snapshot.

### 3. Built-in Service Presets
One-click bundles of CDN/API domains so users do not have to approve dozens of hidden subdomains manually:
- **Home presets:** `youtube`, `whatsapp`, `netflix`, `github`, `microsoft`, `apple`, `google-core`, `telegram`, `zoom`, `spotify`.
- **Server/CLI presets:** `debian-ubuntu-apt`, `docker-hub`, `proxmox-updates`, `ntp-time`, `cloudflare`.

### 4. Blocked DNS Response & Short TTL Strategy
- Configurable between **`ZeroIp`** (default: `NOERROR` with `0.0.0.0` for `A`, `::` for `AAAA`, and `NODATA` for other record types) and **`NxDomain`** (`RCODE=3`).
- Default TTL is **`5` seconds** (configurable). A short TTL ensures:
  1. Clients treat the response as authoritative and do **not** immediately fall back to a secondary DNS server.
  2. Newly approved websites start working almost instantaneously without stale OS DNS caching.

### 5. Built-in DoH Canary Blocking
Blocks by default (unless overridden by Admin Global Hard-Allow or Anti-Lockout):
- `use-application-dns.net` (Firefox DoH canary)
- `mask.icloud.com`, `mask-h2.icloud.com` (Apple iCloud Private Relay)
- `_dns.resolver.arpa` (DDR discovery)
- `dns.google`, `cloudflare-dns.com`, `dns.quad9.net` (well-known public DoH hostnames)

### 6. Upstream DNS Resolution
- **Primary:** DNS-over-HTTPS (DoH) POST (`application/dns-message`) to configured IP-based endpoints (`https://1.1.1.1/dns-query`, `https://9.9.9.9/dns-query`). Connecting by IP avoids bootstrap DNS deadlocks and hides allowed queries from the VDSL ISP.
- **Fallback:** Raw UDP forwarding (`1.1.1.1:53`, `9.9.9.9:53`) if DoH fails or times out.
- **Caching:** In-memory TTL-bounded response cache (clamped `5s..300s`), rewriting the DNS transaction ID for each client request.

## Consequences

- Clients can never override an Admin `GlobalHardBlock`.
- Unknown LAN IPs are automatically discovered as *Unassigned* devices and default-denied until an Admin allows or assigns them.
- DNS hot path performs zero database queries.
