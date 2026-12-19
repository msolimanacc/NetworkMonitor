# ADR 0003 — Client–Server Protocol & Authentication Model

- **Status:** Accepted
- **Date:** 2026-12-19

## Context

The `.NET 11` server communicates with four distinct caller classes:
1. **Admin Browser** (MVC dashboard)
2. **Human Users on Desktop & Mobile Apps** (Rust `egui` UI & Flutter app)
3. **Headless Home Linux Servers** (Rust `netmon-cli`)
4. **Optional NetBird Management VPS** (outbound sync)

We need a single lightweight, standards-based protocol with clean native libraries across `.NET 11`, `Rust`, `Flutter`, and browsers.

## Decisions

### 1. REST JSON (`/api/v1/*`) + Standard WebSockets (`/ws/events`)
- **Chosen over SignalR-only** because standard WebSockets and JSON REST require zero third-party SignalR ports in Rust or Flutter and work reliably through Caddy and NetBird.
- **Chosen over gRPC** to avoid Protobuf codegen pipelines, HTTP/2 proxy tuning, and heavier mobile dependencies.

### 2. Three Isolated Authentication Schemes

| Caller | Scheme | Lifetime & Storage | Scope |
|---|---|---|---|
| **Admin MVC Web Portal** | `AdminCookie` (HttpOnly, SameSite=Lax) | Sliding session cookie | Requires `Role = Admin`. Standard users are rejected (`AccessDenied`). |
| **Desktop / Mobile Users** | `Bearer` JWT (HS256) + opaque Refresh Token | JWT `15m`; Refresh token `30d` (SHA-256 hashed in `refresh_tokens`, rotated & revocable) | Own devices & rules only (`CanSelfApprove` controls direct Allow vs `ApprovalRequest`). Admin JWTs have full scope. |
| **Headless Server CLI** | Setup Key (`nm_sk_*`) → Device Machine Token (`nm_dt_*`) | Both SHA-256 hashed in PostgreSQL (`setup_keys`, `device_tokens`); instantly revocable | Enrollment, heartbeat, policy pull, and receiving Admin WebSocket commands for that single `DeviceId`. |

### 3. Hierarchical Self-Service Enforcement
- When a standard user calls `POST /api/v1/rules` with `action = Allow`:
  1. Server checks if an active `GlobalHardBlock` matches the pattern → returns `403 Forbidden`.
  2. If `user.CanSelfApprove == true` → creates the `DnsRule`, reloads `PolicyCacheService`, broadcasts `rule.changed`, and returns `201 Created`.
  3. If `user.CanSelfApprove == false` → creates a pending `ApprovalRequest`, broadcasts `request.updated` to Admins, and returns `202 Accepted`.
- Standard users may only delete rules where `CreatedByUserId == currentUser.Id` and `Scope` is `User` or `Device`.

### 4. WebSocket Isolation (`/ws/events`)
WebSocket connections authenticate via Admin Cookie (same-origin enforced), `Authorization: Bearer` header, or `X-Device-Token` header. Query-string tokens (`?access_token=` / `?device_token=`) are disabled by default and only accepted when `WebSockets:AllowQueryToken=true` is explicitly enabled.
- **Admin connections:** Receive all events (`dns.query`, `rule.changed`, `request.updated`, `device.updated`, `mode.changed`).
- **Standard User connections:** Receive only `mode.changed` and events tied to devices owned by that `UserId` (or their own `userId`).
- **Server CLI connections:** Receive only `mode.changed` and targeted Admin remote commands (`command.sync_policy`, `command.set_enforcement`, `command.revoke`) for their specific `DeviceId`.

### 5. Optional NetBird Management API Sync
- Configured from Admin Settings (`NetBirdApiUrl`, `NetBirdApiToken`).
- Runs every 60 seconds (plus manual **Sync Now** button) calling `GET {NetBirdApiUrl}/api/peers` with `Authorization: Token {NetBirdApiToken}`.
- Upserts devices by `NetBirdPeerId` with `Name`, `Hostname`, `NetBirdIp`, `OsType`, and `LastSeenUtc`.
- Gracefully skips sync if unconfigured or temporarily unreachable.
