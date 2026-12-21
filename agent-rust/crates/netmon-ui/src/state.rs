use chrono::{DateTime, Utc};
use netmon_core::{
    DaemonStatus, DeviceDto, DnsQueryPayload, DnsRuleDto, ModeChangedPayload, RuleAction,
    RuleScope, ServicePresetDto, TrafficLogDto, UserProfile, WsEnvelope,
};
use uuid::Uuid;

pub const MAX_FEED_ITEMS: usize = 200;

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum AppTab {
    LiveFeed,
    Devices,
    Rules,
    Settings,
}

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum TrayBadge {
    ConnectedLocked,
    MonitorOrBypass,
    LockdownOrDisconnected,
}

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum ApprovalMode {
    SelfApprove,
    RequestOnly,
}

#[derive(Debug, Clone, PartialEq, Eq)]
pub struct FeedActionButton {
    pub label: &'static str,
    pub duration_minutes: Option<i32>,
    pub mode: ApprovalMode,
}

#[derive(Debug, Clone, PartialEq)]
pub struct FeedEntry {
    pub timestamp_utc: DateTime<Utc>,
    pub client_ip: String,
    pub device_id: Option<Uuid>,
    pub domain: String,
    pub query_type: String,
    pub action_taken: String,
    pub reason: String,
    pub latency_ms: f64,
}

impl From<TrafficLogDto> for FeedEntry {
    fn from(log: TrafficLogDto) -> Self {
        Self {
            timestamp_utc: log.timestamp_utc,
            client_ip: log.client_ip.unwrap_or_default(),
            device_id: log.device_id,
            domain: log.domain,
            query_type: log.query_type,
            action_taken: log.action_taken,
            reason: log.reason.unwrap_or_default(),
            latency_ms: log.latency_ms,
        }
    }
}

#[derive(Debug, Clone)]
pub struct AppState {
    pub server_url: String,
    pub username_input: String,
    pub password_input: String,

    pub access_token: Option<String>,
    pub refresh_token: Option<String>,
    pub user: Option<UserProfile>,
    pub selected_device_id: Option<Uuid>,

    pub active_tab: AppTab,
    pub master_mode: String,
    pub dns_enabled: bool,
    pub ws_connected: bool,
    pub busy: bool,
    pub status_banner: Option<String>,
    pub error_banner: Option<String>,

    pub feed: Vec<FeedEntry>,
    pub feed_denied_only: bool,
    pub devices: Vec<DeviceDto>,
    pub rules: Vec<DnsRuleDto>,
    pub presets: Vec<ServicePresetDto>,
    pub daemon_status: Option<DaemonStatus>,

    pub new_rule_pattern: String,
    pub new_rule_action: RuleAction,
    pub new_rule_duration_minutes: String,
}

impl Default for AppState {
    fn default() -> Self {
        Self {
            server_url: "http://127.0.0.1:8080".to_string(),
            username_input: String::new(),
            password_input: String::new(),
            access_token: None,
            refresh_token: None,
            user: None,
            selected_device_id: None,
            active_tab: AppTab::LiveFeed,
            master_mode: "Unknown".to_string(),
            dns_enabled: false,
            ws_connected: false,
            busy: false,
            status_banner: None,
            error_banner: None,
            feed: Vec::new(),
            feed_denied_only: false,
            devices: Vec::new(),
            rules: Vec::new(),
            presets: Vec::new(),
            daemon_status: None,
            new_rule_pattern: String::new(),
            new_rule_action: RuleAction::Allow,
            new_rule_duration_minutes: "60".to_string(),
        }
    }
}

impl AppState {
    pub fn is_authenticated(&self) -> bool {
        self.access_token.is_some() && self.user.is_some()
    }

    pub fn can_self_approve(&self) -> bool {
        self.user
            .as_ref()
            .map(|u| u.can_self_approve || u.role.eq_ignore_ascii_case("Admin"))
            .unwrap_or(false)
    }

    pub fn approval_mode(&self) -> ApprovalMode {
        if self.can_self_approve() {
            ApprovalMode::SelfApprove
        } else {
            ApprovalMode::RequestOnly
        }
    }

    /// Returns the action buttons rendered on each blocked domain row in the Live Feed.
    /// Users with `can_self_approve` (or Admins) see 1-click Allow 15m / 1h / Forever;
    /// request-only users see a Request Approval action.
    pub fn feed_action_buttons(&self) -> Vec<FeedActionButton> {
        match self.approval_mode() {
            ApprovalMode::SelfApprove => vec![
                FeedActionButton {
                    label: "Allow 15m",
                    duration_minutes: Some(15),
                    mode: ApprovalMode::SelfApprove,
                },
                FeedActionButton {
                    label: "Allow 1h",
                    duration_minutes: Some(60),
                    mode: ApprovalMode::SelfApprove,
                },
                FeedActionButton {
                    label: "Forever",
                    duration_minutes: None,
                    mode: ApprovalMode::SelfApprove,
                },
            ],
            ApprovalMode::RequestOnly => vec![FeedActionButton {
                label: "Request Approval",
                duration_minutes: Some(60),
                mode: ApprovalMode::RequestOnly,
            }],
        }
    }

    pub fn default_rule_scope(&self) -> RuleScope {
        if self.selected_device_id.is_some() {
            RuleScope::Device
        } else {
            RuleScope::User
        }
    }

    /// Prepends a new feed entry and caps memory usage at `MAX_FEED_ITEMS` (200).
    pub fn push_feed_entry(&mut self, entry: FeedEntry) {
        self.feed.insert(0, entry);
        if self.feed.len() > MAX_FEED_ITEMS {
            self.feed.truncate(MAX_FEED_ITEMS);
        }
    }

    pub fn replace_feed_from_logs(&mut self, logs: Vec<TrafficLogDto>) {
        self.feed = logs
            .into_iter()
            .take(MAX_FEED_ITEMS)
            .map(FeedEntry::from)
            .collect();
    }

    pub fn ingest_ws_event(&mut self, env: WsEnvelope) {
        match env.event_type.as_str() {
            "dns.query" => {
                if let Ok(payload) = serde_json::from_value::<DnsQueryPayload>(env.payload) {
                    self.push_feed_entry(FeedEntry {
                        timestamp_utc: env.timestamp_utc,
                        client_ip: payload.client_ip.unwrap_or_default(),
                        device_id: env.device_id,
                        domain: payload.domain,
                        query_type: payload.query_type,
                        action_taken: payload.action_taken,
                        reason: payload.reason.unwrap_or_default(),
                        latency_ms: payload.latency_ms,
                    });
                }
            }
            "mode.changed" => {
                if let Ok(payload) = serde_json::from_value::<ModeChangedPayload>(env.payload) {
                    self.master_mode = payload.master_mode;
                }
            }
            _ => {}
        }
    }

    pub fn tray_badge(&self) -> TrayBadge {
        if !self.is_authenticated() || self.master_mode.eq_ignore_ascii_case("Lockdown") {
            return TrayBadge::LockdownOrDisconnected;
        }
        if self.master_mode.eq_ignore_ascii_case("MonitorOnly") {
            return TrayBadge::MonitorOrBypass;
        }
        if let Some(ds) = &self.daemon_status {
            if ds.running && ds.dns_locked && ds.firewall_active {
                return TrayBadge::ConnectedLocked;
            }
            return TrayBadge::MonitorOrBypass;
        }
        TrayBadge::MonitorOrBypass
    }

    pub fn clear_session(&mut self) {
        self.access_token = None;
        self.refresh_token = None;
        self.user = None;
        self.selected_device_id = None;
        self.password_input.clear();
        self.ws_connected = false;
        self.feed.clear();
        self.devices.clear();
        self.rules.clear();
        self.presets.clear();
        self.status_banner = None;
        self.error_banner = None;
        self.active_tab = AppTab::LiveFeed;
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use serde_json::json;

    fn sample_user(role: &str, can_self_approve: bool) -> UserProfile {
        UserProfile {
            id: Uuid::new_v4(),
            username: "tester".to_string(),
            role: role.to_string(),
            can_self_approve,
            is_active: true,
        }
    }

    #[test]
    fn live_feed_is_capped_at_200_items_with_newest_first() {
        let mut st = AppState::default();
        for i in 0..260 {
            st.push_feed_entry(FeedEntry {
                timestamp_utc: Utc::now(),
                client_ip: "192.0.2.50".to_string(),
                device_id: None,
                domain: format!("host-{i}.example.com"),
                query_type: "A".to_string(),
                action_taken: "Deny".to_string(),
                reason: "DefaultDeny".to_string(),
                latency_ms: 1.5,
            });
        }

        assert_eq!(st.feed.len(), MAX_FEED_ITEMS);
        assert_eq!(st.feed.first().unwrap().domain, "host-259.example.com");
        assert_eq!(st.feed.last().unwrap().domain, "host-60.example.com");
    }

    #[test]
    fn feed_buttons_reflect_can_self_approve_vs_request_only() {
        let mut st = AppState {
            user: Some(sample_user("User", true)),
            ..Default::default()
        };

        // Standard self-approve user
        assert_eq!(st.approval_mode(), ApprovalMode::SelfApprove);
        let allow_btns = st.feed_action_buttons();
        assert_eq!(allow_btns.len(), 3);
        assert_eq!(allow_btns[0].label, "Allow 15m");
        assert_eq!(allow_btns[0].duration_minutes, Some(15));
        assert_eq!(allow_btns[1].label, "Allow 1h");
        assert_eq!(allow_btns[1].duration_minutes, Some(60));
        assert_eq!(allow_btns[2].label, "Forever");
        assert_eq!(allow_btns[2].duration_minutes, None);

        // Request-only user
        st.user = Some(sample_user("User", false));
        assert_eq!(st.approval_mode(), ApprovalMode::RequestOnly);
        let req_btns = st.feed_action_buttons();
        assert_eq!(req_btns.len(), 1);
        assert_eq!(req_btns[0].label, "Request Approval");
        assert_eq!(req_btns[0].mode, ApprovalMode::RequestOnly);

        // Admin always can self-approve
        st.user = Some(sample_user("Admin", false));
        assert_eq!(st.approval_mode(), ApprovalMode::SelfApprove);
    }

    #[test]
    fn ingests_ws_dns_query_and_mode_changed_events() {
        let mut st = AppState::default();
        st.ingest_ws_event(WsEnvelope {
            event_type: "dns.query".to_string(),
            timestamp_utc: Utc::now(),
            device_id: Some(Uuid::new_v4()),
            owner_user_id: None,
            payload: json!({
                "clientIp": "192.0.2.42",
                "domain": "blocked.example.com",
                "queryType": "A",
                "actionTaken": "Deny",
                "reason": "DefaultDeny",
                "latencyMs": 2.35
            }),
        });
        assert_eq!(st.feed.len(), 1);
        assert_eq!(st.feed[0].domain, "blocked.example.com");
        assert!((st.feed[0].latency_ms - 2.35).abs() < f64::EPSILON);

        st.ingest_ws_event(WsEnvelope {
            event_type: "mode.changed".to_string(),
            timestamp_utc: Utc::now(),
            device_id: None,
            owner_user_id: None,
            payload: json!({ "masterMode": "Lockdown" }),
        });
        assert_eq!(st.master_mode, "Lockdown");
        assert_eq!(st.tray_badge(), TrayBadge::LockdownOrDisconnected);
    }

    #[test]
    fn logout_clears_session_state() {
        let mut st = AppState {
            access_token: Some("jwt".into()),
            refresh_token: Some("rt".into()),
            user: Some(sample_user("User", true)),
            ws_connected: true,
            ..Default::default()
        };
        st.push_feed_entry(FeedEntry {
            timestamp_utc: Utc::now(),
            client_ip: "192.0.2.1".into(),
            device_id: None,
            domain: "a.example".into(),
            query_type: "A".into(),
            action_taken: "Allow".into(),
            reason: "".into(),
            latency_ms: 1.0,
        });

        st.clear_session();
        assert!(!st.is_authenticated());
        assert!(!st.ws_connected);
        assert!(st.feed.is_empty());
        assert!(st.devices.is_empty());
        assert!(st.rules.is_empty());
        assert!(st.presets.is_empty());
    }

    #[test]
    fn tray_badge_is_not_green_when_daemon_ipc_unreachable() {
        let st = AppState {
            access_token: Some("jwt".into()),
            user: Some(sample_user("User", true)),
            master_mode: "Strict".to_string(),
            daemon_status: None,
            ..Default::default()
        };
        assert_eq!(st.tray_badge(), TrayBadge::MonitorOrBypass);
    }
}
