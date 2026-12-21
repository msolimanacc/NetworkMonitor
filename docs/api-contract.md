# REST & WebSocket API Contract (`/api/v1` & `/ws/events`)

This contract is shared across the **Phase 1 `.NET 11` server**, **Phase 2 Rust desktop/CLI suite**, and **Phase 3 Flutter mobile/tablet app**.

All timestamps are ISO-8601 UTC. All JSON properties use `camelCase`.

---

## 1. Health

### `GET /api/v1/health` (Anonymous)
```json
{
  "status": "ok",
  "masterMode": "Strict",
  "dnsEnabled": true,
  "dnsPort": 53,
  "serverTimeUtc": "2026-12-19T18:00:00Z"
}
```

---

## 2. Human User Authentication (`/api/v1/auth`)

### `POST /api/v1/auth/login` (Anonymous)
Request:
```json
{ "username": "alice", "password": "secret", "deviceName": "Alice Pixel 8" }
```
Response `200 OK`:
```json
{
  "accessToken": "<jwt>",
  "expiresInSeconds": 900,
  "refreshToken": "<opaque-token>",
  "user": { "id": "uuid", "username": "alice", "role": "User", "canSelfApprove": true }
}
```

### `POST /api/v1/auth/refresh` (Anonymous)
Request: `{ "refreshToken": "<opaque-token>", "deviceName": "Alice Pixel 8" }`
Response `200 OK`: rotated access + refresh token pair **plus `user` object** (matching `/auth/login`). Returns `401` if expired or revoked.

### `POST /api/v1/auth/logout` (Anonymous / Bearer)
Request: `{ "refreshToken": "<opaque-token>" }` → revokes token, returns `204 No Content`.

### `GET /api/v1/auth/me` (Bearer JWT)
Returns `{ "id", "username", "role", "canSelfApprove", "isActive" }`.

---

## 3. Devices (`/api/v1/devices`, Bearer JWT)

### `GET /api/v1/devices/mine`
Returns caller's devices (or all devices if caller is `Admin`).

### `POST /api/v1/devices/register`
Registers or updates a desktop/mobile client device owned by the authenticated user. Returns `409 Conflict` if the supplied `lanIp` or `netBirdIp` is already assigned to another user's device, an unassigned device, or a `ServerCli` host; returns `400 Bad Request` for invalid/reserved/loopback/multicast IPs.
```json
{
  "name": "Alice MacBook",
  "hostname": "alice-mbp.local",
  "lanIp": "192.0.2.42",
  "netBirdIp": "100.64.0.12",
  "osType": "MacOS",
  "osVersion": "15.2",
  "clientKind": "DesktopAgent",
  "agentVersion": "0.1.0"
}
```
Response `200 OK`:
```json
{ "id": "uuid", "name": "Alice MacBook", "lanIp": "192.0.2.42", "netBirdIp": "100.64.0.12", "overrideMode": "Inherit" }
```

### `POST /api/v1/devices/{id}/heartbeat`
Reports online status, current IPs, agent version, and firewall health:
```json
{
  "lanIp": "192.0.2.42",
  "netBirdIp": "100.64.0.12",
  "agentVersion": "0.1.0",
  "firewallActive": true,
  "dnsLocked": true
}
```

---

## 4. Rules & Service Presets (`/api/v1/rules`, `/api/v1/presets`, Bearer JWT)

### `GET /api/v1/rules`
Returns applicable rules (Admin sees all; User sees global rules + their own user/device rules), including `createdByUserId` and server-computed `canDelete`.

### `POST /api/v1/rules`
Request:
```json
{
  "pattern": "example.com",
  "matchType": "Wildcard",
  "action": "Allow",
  "scope": "Device",
  "deviceId": "uuid",
  "durationMinutes": 60,
  "note": "Temporary access"
}
```
Responses:
- **`201 Created`** — Rule created immediately (Admin, Deny rule, or `CanSelfApprove = true`).
- **`202 Accepted`** — User has `CanSelfApprove = false` and requested `Allow`; returns `{ "requestId", "status", "domain", "deviceId" }`.
- **`403 Forbidden`** — Standard user attempted to allow a domain blocked by an Admin `GlobalHardBlock` or a built-in DoH canary domain, targeted another user's device, or attempted `GlobalHardBlock`/`GlobalHardAllow`.

### `DELETE /api/v1/rules/{id}`
Deletes rule (Admin can delete any; standard user can delete only rules they created on their own account/currently owned device, and `CanSelfApprove = false` users cannot delete `Deny` rules).

### `GET /api/v1/presets`
Lists built-in Home and Server service presets with their domain arrays.

### `POST /api/v1/presets/{key}/toggle`
Request: `{ "enabled": true, "scope": "Device", "deviceId": "uuid", "durationMinutes": null }`
Applies or removes rules belonging to preset `{key}` (returns `403` for `CanSelfApprove = false` users on both enable and disable; non-Admins only remove preset rules they created; skips Admin `GlobalHardBlock` and DoH canary domains).

---

## 5. Traffic Logs (`/api/v1/traffic/recent`, Bearer JWT)

### `GET /api/v1/traffic/recent?deviceId={uuid}&action={Allow|Deny}&limit=100`
Returns recent DNS query logs strictly scoped to the caller's devices (all devices for Admin). `limit` clamped to `1..500`.

---

## 6. Headless Server CLI API (`/api/v1/cli`)

### `POST /api/v1/cli/enroll` (Anonymous — Setup Key Auth)
Enrolls a Linux home server using a Setup Key created on the Admin `/SetupKeys` page.
Request:
```json
{
  "setupKey": "nm_sk_...",
  "hostname": "media-server-01",
  "displayName": "Media Server",
  "lanIp": "192.0.2.50",
  "netBirdIp": "100.64.0.50",
  "osType": "Linux",
  "osVersion": "Ubuntu 24.04",
  "agentVersion": "0.1.0"
}
```
Response `201 Created`:
```json
{
  "deviceId": "uuid",
  "deviceToken": "nm_dt_...",
  "name": "Media Server",
  "overrideMode": "Strict",
  "dnsServer": "192.0.2.10",
  "dnsPort": 53,
  "appliedPresets": ["debian-ubuntu-apt", "ntp-time"]
}
```
Returns `401` for unknown/revoked/expired/exhausted setup keys, `400 Bad Request` for invalid IP/`osType`, and `409 Conflict` if the requested `lanIp`/`netBirdIp` is already assigned to another device.

### `POST /api/v1/cli/heartbeat` (`X-Device-Token: nm_dt_...`)
Request: `{ "lanIp", "netBirdIp", "agentVersion", "firewallActive", "dnsLocked" }`
Response `200 OK`: `{ "ok": true, "serverTimeUtc": "..." }`.

### `GET /api/v1/cli/policy` (`X-Device-Token: nm_dt_...`)
Response `200 OK`:
```json
{
  "deviceId": "uuid",
  "masterMode": "Strict",
  "overrideMode": "Strict",
  "maintenanceBypassUntilUtc": null,
  "enforcementEnabled": true,
  "dnsPort": 53,
  "protectedDomains": ["netbird.example.com"],
  "blockedDohHostnames": ["dns.google", "cloudflare-dns.com", "dns.quad9.net"],
  "activeRules": [
    { "id": "uuid", "pattern": "deb.debian.org", "matchType": "Wildcard", "action": "Allow", "scope": "Device", "expiresAtUtc": null }
  ]
}
```

---

## 7. Real-Time WebSocket (`/ws/events`)

### Authentication
- Admin Browser: `AdminCookie` (same-origin `Origin` header validated)
- Desktop / Mobile App: `Authorization: Bearer <jwt>` (query `?access_token=` disabled by default unless `WebSockets:AllowQueryToken=true`)
- Headless Server CLI: `X-Device-Token: <nm_dt_...>` (query `?device_token=` disabled by default unless `WebSockets:AllowQueryToken=true`)

### Envelope Format
```json
{
  "type": "dns.query",
  "timestampUtc": "2026-12-19T18:00:00Z",
  "deviceId": "uuid-or-null",
  "ownerUserId": "uuid-or-null",
  "payload": { ... }
}
```

### Event Types (Server → Client)
| Type | Visibility | Payload |
|---|---|---|
| `dns.query` | Admin + device owner | `{ clientIp, domain, queryType, actionTaken, reason, latencyMs }` |
| `rule.changed` | Admin + affected user | Added/deleted: `{ action, ruleId, pattern, scope, deviceId? }`; preset toggled: `{ action: "preset_toggled", presetKey, enabled, scope, deviceId? }` |
| `request.updated` | Admin + requesting user | `{ requestId, status, domain, deviceId }` |
| `device.updated` | Admin + device owner | `{ deviceId, online?, name?, overrideMode? }` (fields vary by emitter) |
| `mode.changed` | Broadcast to all | `{ masterMode }` |
| `command.sync_policy` | Target CLI device | `{ reason: "admin_requested" }` |
| `command.set_enforcement` | Target CLI device | `{ enabled: true|false }` |
| `command.revoke` | Target CLI device | `{ reason: "revoked_by_admin" }` (server closes socket after sending) |
