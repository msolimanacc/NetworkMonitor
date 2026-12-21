# PostgreSQL 17 Database Schema

Database engine: **PostgreSQL 17** (`postgres:17.5-alpine`), accessed via **EF Core 11** + **`Npgsql.EntityFrameworkCore.PostgreSQL 11.0.0`**.

## Entity-Relationship Diagram

```mermaid
erDiagram
    users ||--o{ refresh_tokens : "owns"
    users ||--o{ devices : "owns"
    users ||--o{ dns_rules : "scoped/created"
    users ||--o{ approval_requests : "requests/reviews"
    users ||--o{ setup_keys : "creates"
    setup_keys ||--o{ devices : "enrolls"
    devices ||--o{ device_tokens : "authenticates"
    devices ||--o{ dns_rules : "scoped"
    devices ||--o{ approval_requests : "subject"
    devices ||--o{ dns_query_logs : "generates"
```

## Tables

### `users`
Stores Admin and standard client user accounts.
- `id` (`uuid`, PK)
- `username` (`varchar(64)`, **unique index**)
- `password_hash` (`text`, PBKDF2-HMAC-SHA512 via `PasswordHasher<AppUser>`)
- `role` (`varchar(16)`: `Admin` | `User`)
- `can_self_approve` (`boolean`, default `true`)
- `is_active` (`boolean`, default `true`)
- `created_at_utc` (`timestamptz`)

### `refresh_tokens`
Revocable refresh tokens for desktop & mobile human users.
- `id` (`uuid`, PK)
- `user_id` (`uuid`, FK → `users.id`, cascade delete)
- `token_hash` (`varchar(128)`, **unique index**, SHA-256 hex)
- `device_name` (`varchar(128)`, nullable)
- `expires_at_utc` (`timestamptz`)
- `revoked_at_utc` (`timestamptz`, nullable)
- `created_at_utc` (`timestamptz`)

### `setup_keys`
NetBird-style enrollment keys for headless home Linux servers (`netmon-cli`).
- `id` (`uuid`, PK)
- `name` (`varchar(128)`)
- `key_hash` (`varchar(128)`, **unique index**, SHA-256 hex of raw `nm_sk_*` key)
- `key_prefix` (`varchar(24)`, safe display prefix e.g. `nm_sk_ab12cd34…`)
- `is_reusable` (`boolean`)
- `max_uses` (`int`, nullable — `null` means unlimited for reusable keys)
- `used_count` (`int`, default `0`)
- `expires_at_utc` (`timestamptz`, nullable)
- `is_revoked` (`boolean`, default `false`)
- `default_override_mode` (`varchar(24)`: `Inherit` | `Strict` | `Unrestricted` | `Blocked`)
- `auto_assign_presets_csv` (`varchar(512)`, comma-separated preset keys applied on enrollment)
- `created_by_user_id` (`uuid`, FK → `users.id`, set null)
- `created_at_utc` (`timestamptz`)
- `last_used_at_utc` (`timestamptz`, nullable)

### `devices`
Represents every LAN device, NetBird peer, desktop agent, mobile device, and enrolled CLI server.
- `id` (`uuid`, PK)
- `name` (`varchar(128)`)
- `hostname` (`varchar(255)`, nullable)
- `lan_ip` (`varchar(64)`, nullable, **unique filtered index** `WHERE "LanIp" IS NOT NULL`)
- `net_bird_ip` (`varchar(64)`, nullable, **unique filtered index** `WHERE "NetBirdIp" IS NOT NULL`)
- `net_bird_peer_id` (`varchar(128)`, nullable, **indexed**)
- `os_type` (`varchar(24)`: `Unknown` | `Windows` | `MacOS` | `Linux` | `Android` | `iOS` | `IoT`)
- `os_version` (`varchar(128)`, nullable)
- `client_kind` (`varchar(24)`: `LanOnly` | `DesktopAgent` | `MobileApp` | `ServerCli`)
- `agent_version` (`varchar(64)`, nullable)
- `firewall_active` (`boolean`, default `false`)
- `dns_locked` (`boolean`, default `false`)
- `owner_user_id` (`uuid`, nullable, FK → `users.id`, set null, **indexed**)
- `setup_key_id` (`uuid`, nullable, FK → `setup_keys.id`, set null)
- `override_mode` (`varchar(24)`: `Inherit` | `Strict` | `Unrestricted` | `Blocked`)
- `maintenance_bypass_until_utc` (`timestamptz`, nullable)
- `is_managed_agent` (`boolean`, default `false`)
- `last_seen_utc` (`timestamptz`)
- `created_at_utc` (`timestamptz`)

### `device_tokens`
Machine tokens authenticating headless `netmon-cli` server clients.
- `id` (`uuid`, PK)
- `device_id` (`uuid`, FK → `devices.id`, cascade delete)
- `token_hash` (`varchar(128)`, **unique index**, SHA-256 hex of raw `nm_dt_*` token)
- `is_revoked` (`boolean`, default `false`)
- `created_at_utc` (`timestamptz`)
- `revoked_at_utc` (`timestamptz`, nullable)
- `last_used_at_utc` (`timestamptz`, nullable)

### `dns_rules`
Allow/Deny rules across global, user, and device scopes.
- `id` (`uuid`, PK)
- `pattern` (`varchar(255)`, normalized lowercase domain)
- `match_type` (`varchar(16)`: `Wildcard` | `Exact`)
- `action` (`varchar(16)`: `Allow` | `Deny`)
- `scope` (`varchar(24)`: `GlobalHardBlock` | `GlobalHardAllow` | `User` | `Device`)
- `device_id` (`uuid`, nullable, FK → `devices.id`, cascade delete)
- `user_id` (`uuid`, nullable, FK → `users.id`, cascade delete)
- `preset_key` (`varchar(64)`, nullable)
- `expires_at_utc` (`timestamptz`, nullable)
- `created_by_user_id` (`uuid`, nullable, FK → `users.id`, set null)
- `note` (`varchar(255)`, nullable)
- `is_enabled` (`boolean`, default `true`)
- `created_at_utc` (`timestamptz`)
- **Composite index:** `(scope, is_enabled, expires_at_utc)`

### `approval_requests`
Pending requests submitted by users with `can_self_approve = false`.
- `id` (`uuid`, PK)
- `device_id` (`uuid`, FK → `devices.id`, cascade delete)
- `requested_by_user_id` (`uuid`, FK → `users.id`, cascade delete)
- `domain` (`varchar(255)`)
- `suggested_match_type` (`varchar(16)`: `Wildcard` | `Exact`)
- `suggested_duration_minutes` (`int`, nullable)
- `status` (`varchar(16)`: `Pending` | `Approved` | `Denied`)
- `reviewed_by_user_id` (`uuid`, nullable, FK → `users.id`, set null)
- `review_note` (`varchar(255)`, nullable)
- `created_at_utc` (`timestamptz`)
- `reviewed_at_utc` (`timestamptz`, nullable)

### `dns_query_logs`
High-volume query audit trail written asynchronously every `2s` (up to `200` rows per tick; best-effort flush on graceful shutdown).
- `id` (`bigint`, identity PK)
- `timestamp_utc` (`timestamptz`, **descending index**)
- `client_ip` (`varchar(64)`)
- `device_id` (`uuid`, nullable)
- `domain` (`varchar(255)`)
- `query_type` (`varchar(16)`)
- `action_taken` (`varchar(16)`: `Allow` | `Deny`)
- `reason` (`varchar(64)`)
- `matched_rule_id` (`uuid`, nullable)
- `latency_ms` (`double precision`)
- **Composite index:** `(device_id, timestamp_utc)`

### `system_settings`
Runtime configuration managed via Admin Settings MVC page.
- `key` (`varchar(64)`, PK)
- `value` (`text`)
- `updated_at_utc` (`timestamptz`)

Default keys: `MasterMode`, `BlockedResponseMode`, `BlockedTtlSeconds`, `UpstreamDoHServers`, `UpstreamUdpServers`, `LogRetentionDays`, `ProtectedDomains`, `NetBirdApiUrl`, `NetBirdApiToken`.

## Retention Strategy

`BatchedQueryLogWriter` runs a background pruning sweep every 24 hours deleting rows from `dns_query_logs` older than `LogRetentionDays` (default `30` days, configurable in Admin Settings).
