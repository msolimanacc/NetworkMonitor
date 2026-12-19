use chrono::{DateTime, Utc};
use serde::{Deserialize, Deserializer, Serialize, Serializer};
use serde_json::Value;
use uuid::Uuid;

// --- Wire enums matching server/NetworkMonitor.Core/Domain/Enums.cs ---
// Note: Server registers JsonStringEnumConverter globally (Program.cs), so both requests
// and responses use PascalCase strings; the deserializer also accepts integers for compatibility.

macro_rules! wire_enum {
    ($name:ident { $( $(#[$meta:meta])* $variant:ident = $num:expr),+ $(,)? }) => {
        #[derive(Debug, Clone, Copy, PartialEq, Eq, Hash)]
        pub enum $name {
            $( $(#[$meta])* $variant = $num,)+
        }

        impl $name {
            pub fn as_str(self) -> &'static str {
                match self {
                    $(Self::$variant => stringify!($variant),)+
                }
            }

            pub fn from_i64(v: i64) -> Option<Self> {
                match v {
                    $($num => Some(Self::$variant),)+
                    _ => None,
                }
            }

            pub fn from_str_insensitive(s: &str) -> Option<Self> {
                $(if s.eq_ignore_ascii_case(stringify!($variant)) {
                    return Some(Self::$variant);
                })+
                None
            }
        }

        impl Serialize for $name {
            fn serialize<S: Serializer>(&self, serializer: S) -> Result<S::Ok, S::Error> {
                serializer.serialize_str(self.as_str())
            }
        }

        impl<'de> Deserialize<'de> for $name {
            fn deserialize<D: Deserializer<'de>>(deserializer: D) -> Result<Self, D::Error> {
                let val = Value::deserialize(deserializer)?;
                match val {
                    Value::Number(n) => n
                        .as_i64()
                        .and_then(Self::from_i64)
                        .ok_or_else(|| serde::de::Error::custom(format!("invalid {} value: {n}", stringify!($name)))),
                    Value::String(s) => Self::from_str_insensitive(&s)
                        .ok_or_else(|| serde::de::Error::custom(format!("invalid {} string: {s}", stringify!($name)))),
                    other => Err(serde::de::Error::custom(format!(
                        "expected string or integer for {}, got {other}",
                        stringify!($name)
                    ))),
                }
            }
        }
    };
}

wire_enum!(OsType {
    Unknown = 0,
    Windows = 1,
    MacOS = 2,
    Linux = 3,
    Android = 4,
    #[allow(non_camel_case_types)]
    iOS = 5,
    IoT = 6,
});

impl OsType {
    pub fn current() -> Self {
        #[cfg(target_os = "windows")]
        {
            Self::Windows
        }
        #[cfg(target_os = "macos")]
        {
            Self::MacOS
        }
        #[cfg(target_os = "linux")]
        {
            Self::Linux
        }
        #[cfg(not(any(target_os = "windows", target_os = "macos", target_os = "linux")))]
        {
            Self::Unknown
        }
    }
}

wire_enum!(ClientKind {
    LanOnly = 0,
    DesktopAgent = 1,
    MobileApp = 2,
    ServerCli = 3,
});

wire_enum!(DomainMatchType {
    Wildcard = 0,
    Exact = 1,
});

wire_enum!(RuleAction {
    Allow = 0,
    Deny = 1,
});

wire_enum!(RuleScope {
    GlobalHardBlock = 0,
    GlobalHardAllow = 1,
    User = 2,
    Device = 3,
});

// --- 1. Health ---

#[derive(Debug, Clone, Serialize, Deserialize, PartialEq, Eq)]
#[serde(rename_all = "camelCase")]
pub struct HealthResponse {
    pub status: String,
    pub master_mode: String,
    pub dns_enabled: bool,
    pub dns_port: u16,
    pub server_time_utc: DateTime<Utc>,
}

// --- 2. Human User Authentication ---

#[derive(Clone, Serialize, Deserialize, PartialEq, Eq)]
#[serde(rename_all = "camelCase")]
pub struct LoginRequest {
    pub username: String,
    pub password: String,
    #[serde(skip_serializing_if = "Option::is_none")]
    pub device_name: Option<String>,
}

impl std::fmt::Debug for LoginRequest {
    fn fmt(&self, f: &mut std::fmt::Formatter<'_>) -> std::fmt::Result {
        f.debug_struct("LoginRequest")
            .field("username", &self.username)
            .field("password", &"[REDACTED]")
            .field("device_name", &self.device_name)
            .finish()
    }
}

#[derive(Debug, Clone, Serialize, Deserialize, PartialEq, Eq)]
#[serde(rename_all = "camelCase")]
pub struct RefreshRequest {
    pub refresh_token: String,
    #[serde(skip_serializing_if = "Option::is_none")]
    pub device_name: Option<String>,
}

#[derive(Debug, Clone, Serialize, Deserialize, PartialEq, Eq)]
#[serde(rename_all = "camelCase")]
pub struct LogoutRequest {
    #[serde(skip_serializing_if = "Option::is_none")]
    pub refresh_token: Option<String>,
}

#[derive(Debug, Clone, Serialize, Deserialize, PartialEq, Eq)]
#[serde(rename_all = "camelCase")]
pub struct UserProfile {
    pub id: Uuid,
    pub username: String,
    pub role: String,
    pub can_self_approve: bool,
    #[serde(default = "default_true")]
    pub is_active: bool,
}

fn default_true() -> bool {
    true
}

#[derive(Debug, Clone, Serialize, Deserialize, PartialEq, Eq)]
#[serde(rename_all = "camelCase")]
pub struct AuthResponse {
    pub access_token: String,
    pub expires_in_seconds: u64,
    pub refresh_token: String,
    pub user: UserProfile,
}

// --- 3. Devices ---

#[derive(Debug, Clone, Serialize, Deserialize, PartialEq, Eq)]
#[serde(rename_all = "camelCase")]
pub struct DeviceDto {
    pub id: Uuid,
    pub name: String,
    #[serde(default)]
    pub hostname: Option<String>,
    #[serde(default)]
    pub lan_ip: Option<String>,
    #[serde(default)]
    pub net_bird_ip: Option<String>,
    #[serde(default)]
    pub os_type: Option<String>,
    #[serde(default)]
    pub os_version: Option<String>,
    #[serde(default)]
    pub client_kind: Option<String>,
    #[serde(default)]
    pub agent_version: Option<String>,
    #[serde(default)]
    pub firewall_active: bool,
    #[serde(default)]
    pub dns_locked: bool,
    #[serde(default)]
    pub owner_user_id: Option<Uuid>,
    pub override_mode: String,
    #[serde(default)]
    pub maintenance_bypass_until_utc: Option<DateTime<Utc>>,
    #[serde(default)]
    pub is_managed_agent: bool,
    #[serde(default)]
    pub last_seen_utc: Option<DateTime<Utc>>,
}

#[derive(Debug, Clone, Serialize, Deserialize, PartialEq, Eq)]
#[serde(rename_all = "camelCase")]
pub struct RegisterDeviceRequest {
    pub name: String,
    #[serde(skip_serializing_if = "Option::is_none")]
    pub hostname: Option<String>,
    #[serde(skip_serializing_if = "Option::is_none")]
    pub lan_ip: Option<String>,
    #[serde(skip_serializing_if = "Option::is_none")]
    pub net_bird_ip: Option<String>,
    pub os_type: OsType,
    #[serde(skip_serializing_if = "Option::is_none")]
    pub os_version: Option<String>,
    pub client_kind: ClientKind,
    #[serde(skip_serializing_if = "Option::is_none")]
    pub agent_version: Option<String>,
}

#[derive(Debug, Clone, Serialize, Deserialize, PartialEq, Eq)]
#[serde(rename_all = "camelCase")]
pub struct RegisterDeviceResponse {
    pub id: Uuid,
    pub name: String,
    #[serde(default)]
    pub lan_ip: Option<String>,
    #[serde(default)]
    pub net_bird_ip: Option<String>,
    pub override_mode: String,
}

#[derive(Debug, Clone, Serialize, Deserialize, PartialEq, Eq)]
#[serde(rename_all = "camelCase")]
pub struct HeartbeatRequest {
    #[serde(skip_serializing_if = "Option::is_none")]
    pub lan_ip: Option<String>,
    #[serde(skip_serializing_if = "Option::is_none")]
    pub net_bird_ip: Option<String>,
    #[serde(skip_serializing_if = "Option::is_none")]
    pub agent_version: Option<String>,
    pub firewall_active: bool,
    pub dns_locked: bool,
}

#[derive(Debug, Clone, Serialize, Deserialize, PartialEq, Eq)]
#[serde(rename_all = "camelCase")]
pub struct HeartbeatResponse {
    pub ok: bool,
    pub server_time_utc: DateTime<Utc>,
}

// --- 4. Rules & Service Presets ---

#[derive(Debug, Clone, Serialize, Deserialize, PartialEq, Eq)]
#[serde(rename_all = "camelCase")]
pub struct DnsRuleDto {
    pub id: Uuid,
    pub pattern: String,
    pub match_type: String,
    pub action: String,
    pub scope: String,
    #[serde(default)]
    pub device_id: Option<Uuid>,
    #[serde(default)]
    pub user_id: Option<Uuid>,
    #[serde(default)]
    pub created_by_user_id: Option<Uuid>,
    #[serde(default)]
    pub can_delete: bool,
    #[serde(default)]
    pub preset_key: Option<String>,
    #[serde(default)]
    pub expires_at_utc: Option<DateTime<Utc>>,
    #[serde(default)]
    pub note: Option<String>,
    #[serde(default = "default_true")]
    pub is_enabled: bool,
    #[serde(default)]
    pub created_at_utc: Option<DateTime<Utc>>,
}

#[derive(Debug, Clone, Serialize, Deserialize, PartialEq, Eq)]
#[serde(rename_all = "camelCase")]
pub struct CreateRuleRequest {
    pub pattern: String,
    pub match_type: DomainMatchType,
    pub action: RuleAction,
    pub scope: RuleScope,
    #[serde(skip_serializing_if = "Option::is_none")]
    pub device_id: Option<Uuid>,
    #[serde(skip_serializing_if = "Option::is_none")]
    pub duration_minutes: Option<i32>,
    #[serde(skip_serializing_if = "Option::is_none")]
    pub note: Option<String>,
}

#[derive(Debug, Clone, Serialize, Deserialize, PartialEq, Eq)]
#[serde(rename_all = "camelCase")]
pub struct ApprovalRequestDto {
    #[serde(alias = "id")]
    pub request_id: Uuid,
    pub status: String,
    pub domain: String,
    pub device_id: Uuid,
}

#[derive(Debug, Clone, Serialize, Deserialize, PartialEq, Eq)]
#[serde(rename_all = "camelCase")]
pub struct ServicePresetDto {
    pub key: String,
    pub display_name: String,
    pub category: String,
    #[serde(default)]
    pub description: Option<String>,
    pub domains: Vec<String>,
}

#[derive(Debug, Clone, Serialize, Deserialize, PartialEq, Eq)]
#[serde(rename_all = "camelCase")]
pub struct TogglePresetRequest {
    pub enabled: bool,
    pub scope: RuleScope,
    #[serde(skip_serializing_if = "Option::is_none")]
    pub device_id: Option<Uuid>,
    #[serde(skip_serializing_if = "Option::is_none")]
    pub duration_minutes: Option<i32>,
}

#[derive(Debug, Clone, Serialize, Deserialize, PartialEq, Eq)]
#[serde(rename_all = "camelCase")]
pub struct TogglePresetResponse {
    pub preset: String,
    pub enabled: bool,
    pub count: usize,
    pub domains: Vec<String>,
}

// --- 5. Traffic Logs ---

#[derive(Debug, Clone, Serialize, Deserialize, PartialEq)]
#[serde(rename_all = "camelCase")]
pub struct TrafficLogDto {
    #[serde(default)]
    pub id: Option<i64>,
    pub timestamp_utc: DateTime<Utc>,
    #[serde(default)]
    pub client_ip: Option<String>,
    #[serde(default)]
    pub device_id: Option<Uuid>,
    pub domain: String,
    pub query_type: String,
    pub action_taken: String,
    #[serde(default)]
    pub reason: Option<String>,
    #[serde(default)]
    pub matched_rule_id: Option<Uuid>,
    #[serde(default)]
    pub latency_ms: f64,
}

// --- 6. Headless Server CLI ---

#[derive(Clone, Serialize, Deserialize, PartialEq, Eq)]
#[serde(rename_all = "camelCase")]
pub struct CliEnrollRequest {
    pub setup_key: String,
    pub hostname: String,
    #[serde(skip_serializing_if = "Option::is_none")]
    pub display_name: Option<String>,
    #[serde(skip_serializing_if = "Option::is_none")]
    pub lan_ip: Option<String>,
    #[serde(skip_serializing_if = "Option::is_none")]
    pub net_bird_ip: Option<String>,
    pub os_type: OsType,
    #[serde(skip_serializing_if = "Option::is_none")]
    pub os_version: Option<String>,
    #[serde(skip_serializing_if = "Option::is_none")]
    pub agent_version: Option<String>,
}

impl std::fmt::Debug for CliEnrollRequest {
    fn fmt(&self, f: &mut std::fmt::Formatter<'_>) -> std::fmt::Result {
        f.debug_struct("CliEnrollRequest")
            .field("setup_key", &"[REDACTED]")
            .field("hostname", &self.hostname)
            .field("display_name", &self.display_name)
            .field("lan_ip", &self.lan_ip)
            .field("net_bird_ip", &self.net_bird_ip)
            .field("os_type", &self.os_type)
            .field("os_version", &self.os_version)
            .field("agent_version", &self.agent_version)
            .finish()
    }
}

#[derive(Debug, Clone, Serialize, Deserialize, PartialEq, Eq)]
#[serde(rename_all = "camelCase")]
pub struct CliEnrollResponse {
    pub device_id: Uuid,
    pub device_token: String,
    pub name: String,
    pub override_mode: String,
    pub dns_server: String,
    pub dns_port: u16,
    #[serde(default)]
    pub applied_presets: Vec<String>,
}

#[derive(Debug, Clone, Serialize, Deserialize, PartialEq, Eq)]
#[serde(rename_all = "camelCase")]
pub struct CliHeartbeatRequest {
    #[serde(skip_serializing_if = "Option::is_none")]
    pub lan_ip: Option<String>,
    #[serde(skip_serializing_if = "Option::is_none")]
    pub net_bird_ip: Option<String>,
    #[serde(skip_serializing_if = "Option::is_none")]
    pub agent_version: Option<String>,
    pub firewall_active: bool,
    pub dns_locked: bool,
}

#[derive(Debug, Clone, Serialize, Deserialize, PartialEq, Eq)]
#[serde(rename_all = "camelCase")]
pub struct CliPolicyRuleDto {
    pub id: Uuid,
    pub pattern: String,
    pub match_type: String,
    pub action: String,
    pub scope: String,
    #[serde(default)]
    pub expires_at_utc: Option<DateTime<Utc>>,
}

#[derive(Debug, Clone, Serialize, Deserialize, PartialEq, Eq)]
#[serde(rename_all = "camelCase")]
pub struct CliPolicyResponse {
    pub device_id: Uuid,
    pub master_mode: String,
    pub override_mode: String,
    #[serde(default)]
    pub maintenance_bypass_until_utc: Option<DateTime<Utc>>,
    pub enforcement_enabled: bool,
    pub dns_port: u16,
    #[serde(default)]
    pub protected_domains: Vec<String>,
    #[serde(default)]
    pub blocked_doh_hostnames: Vec<String>,
    #[serde(default)]
    pub active_rules: Vec<CliPolicyRuleDto>,
}

// --- 7. Real-Time WebSocket ---

#[derive(Debug, Clone, Serialize, Deserialize, PartialEq)]
#[serde(rename_all = "camelCase")]
pub struct WsEnvelope {
    #[serde(rename = "type")]
    pub event_type: String,
    pub timestamp_utc: DateTime<Utc>,
    #[serde(default)]
    pub device_id: Option<Uuid>,
    #[serde(default)]
    pub owner_user_id: Option<Uuid>,
    #[serde(default)]
    pub payload: Value,
}

#[derive(Debug, Clone, Serialize, Deserialize, PartialEq)]
#[serde(rename_all = "camelCase")]
pub struct DnsQueryPayload {
    #[serde(default)]
    pub client_ip: Option<String>,
    pub domain: String,
    #[serde(default = "default_a_record")]
    pub query_type: String,
    pub action_taken: String,
    #[serde(default)]
    pub reason: Option<String>,
    #[serde(default)]
    pub latency_ms: f64,
}

fn default_a_record() -> String {
    "A".to_string()
}

#[derive(Debug, Clone, Serialize, Deserialize, PartialEq, Eq)]
#[serde(rename_all = "camelCase")]
pub struct SetEnforcementPayload {
    pub enabled: bool,
}

#[derive(Debug, Clone, Serialize, Deserialize, PartialEq, Eq)]
#[serde(rename_all = "camelCase")]
pub struct ModeChangedPayload {
    pub master_mode: String,
}

#[derive(Debug, Clone, Serialize, Deserialize, PartialEq, Eq)]
#[serde(rename_all = "camelCase")]
pub struct ReasonPayload {
    #[serde(default)]
    pub reason: Option<String>,
}
