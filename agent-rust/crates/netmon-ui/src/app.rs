use std::sync::mpsc;

use eframe::egui::{self, Color32, RichText, ScrollArea, Vec2};
use netmon_core::{
    default_client_config_dir, ApiClient, ClientCredentials, CreateRuleOutcome, CreateRuleRequest,
    DaemonStatus, DeviceDto, DnsRuleDto, DomainMatchType, HealthResponse, IpcClient, IpcCommand,
    LoginRequest, LogoutRequest, RuleAction, RuleScope, ServicePresetDto, TogglePresetRequest,
    TrafficLogDto, WsAuth, WsClient, WsClientConfig, WsEnvelope,
};
use tokio::sync::watch;
use uuid::Uuid;

use crate::state::{AppState, AppTab, ApprovalMode, TrayBadge};
use crate::tray::SystemTray;

enum UiEvent {
    LoginOk {
        server_url: String,
        access_token: String,
        refresh_token: String,
        user: netmon_core::UserProfile,
    },
    TokenRefreshed {
        epoch: u64,
        access_token: String,
        refresh_token: String,
        user: netmon_core::UserProfile,
    },
    Health(HealthResponse),
    Daemon(Option<DaemonStatus>),
    Snapshot {
        epoch: u64,
        devices: Vec<DeviceDto>,
        rules: Vec<DnsRuleDto>,
        presets: Vec<ServicePresetDto>,
        traffic: Vec<TrafficLogDto>,
    },
    WsConnected {
        epoch: u64,
        connected: bool,
    },
    WsEnvelope {
        epoch: u64,
        env: WsEnvelope,
    },
    Status {
        epoch: u64,
        message: String,
    },
    Error {
        epoch: u64,
        message: String,
    },
    SessionExpired {
        epoch: u64,
    },
}

pub struct NetMonApp {
    state: AppState,
    tray: SystemTray,
    runtime: tokio::runtime::Runtime,
    tx: mpsc::Sender<UiEvent>,
    rx: mpsc::Receiver<UiEvent>,
    ws_shutdown: Option<watch::Sender<bool>>,
    session_epoch: u64,
    last_daemon_poll: std::time::Instant,
}

impl NetMonApp {
    pub fn new(cc: &eframe::CreationContext<'_>) -> Self {
        apply_dark_noc_theme(&cc.egui_ctx);
        let runtime = tokio::runtime::Builder::new_multi_thread()
            .worker_threads(2)
            .enable_all()
            .build()
            .expect("failed to initialize Tokio runtime");
        let (tx, rx) = mpsc::channel();
        let mut state = AppState::default();

        // Restore persisted credentials if available
        if let Ok(creds) = ClientCredentials::load(&default_client_config_dir()) {
            state.server_url = creds.server_url;
            state.username_input = creds.username.clone();
            state.access_token = Some(creds.access_token);
            state.refresh_token = Some(creds.refresh_token);
            state.selected_device_id = creds.device_id;
            state.user = Some(netmon_core::UserProfile {
                id: creds.user_id,
                username: creds.username,
                role: creds.role,
                can_self_approve: creds.can_self_approve,
                is_active: true,
            });
        }

        let tray = SystemTray::try_new(state.tray_badge());
        let mut app = Self {
            state,
            tray,
            runtime,
            tx,
            rx,
            ws_shutdown: None,
            session_epoch: 1,
            last_daemon_poll: std::time::Instant::now(),
        };

        app.poll_daemon_status();
        if app.state.is_authenticated() {
            app.refresh_all();
            app.start_ws();
        }
        app
    }

    fn persist_credentials(&self) {
        let (Some(access), Some(refresh), Some(user)) = (
            self.state.access_token.clone(),
            self.state.refresh_token.clone(),
            self.state.user.clone(),
        ) else {
            return;
        };
        let creds = ClientCredentials {
            server_url: self.state.server_url.clone(),
            access_token: access,
            refresh_token: refresh,
            user_id: user.id,
            username: user.username,
            role: user.role,
            can_self_approve: user.can_self_approve,
            device_id: self.state.selected_device_id,
            saved_at_utc: Some(chrono::Utc::now()),
        };
        let _ = creds.save(&default_client_config_dir());
    }

    fn drain_events(&mut self) -> bool {
        let mut had_events = false;
        while let Ok(ev) = self.rx.try_recv() {
            had_events = true;
            match ev {
                UiEvent::LoginOk {
                    server_url,
                    access_token,
                    refresh_token,
                    user,
                } => {
                    self.session_epoch += 1;
                    self.state.busy = false;
                    self.state.error_banner = None;
                    self.state.server_url = server_url;
                    self.state.access_token = Some(access_token);
                    self.state.refresh_token = Some(refresh_token);
                    self.state.password_input.clear();
                    self.state.status_banner = Some(format!("Signed in as {}", user.username));
                    self.state.user = Some(user);
                    self.persist_credentials();
                    self.refresh_all();
                    self.start_ws();
                }
                UiEvent::TokenRefreshed {
                    epoch,
                    access_token,
                    refresh_token,
                    user,
                } => {
                    if epoch != self.session_epoch {
                        continue;
                    }
                    self.state.access_token = Some(access_token);
                    self.state.refresh_token = Some(refresh_token);
                    self.state.user = Some(user);
                    self.persist_credentials();
                    self.start_ws();
                }
                UiEvent::Health(h) => {
                    self.state.master_mode = h.master_mode;
                    self.state.dns_enabled = h.dns_enabled;
                }
                UiEvent::Daemon(ds) => {
                    self.state.daemon_status = ds;
                }
                UiEvent::Snapshot {
                    epoch,
                    devices,
                    rules,
                    presets,
                    traffic,
                } => {
                    if epoch != self.session_epoch {
                        continue;
                    }
                    self.state.busy = false;
                    if self.state.selected_device_id.is_none() {
                        self.state.selected_device_id = devices.first().map(|d| d.id);
                    }
                    self.state.devices = devices;
                    self.state.rules = rules;
                    self.state.presets = presets;
                    self.state.replace_feed_from_logs(traffic);
                }
                UiEvent::WsConnected { epoch, connected } => {
                    if epoch != self.session_epoch {
                        continue;
                    }
                    self.state.ws_connected = connected;
                }
                UiEvent::WsEnvelope { epoch, env } => {
                    if epoch != self.session_epoch {
                        continue;
                    }
                    self.state.ingest_ws_event(env);
                }
                UiEvent::Status { epoch, message } => {
                    if epoch != self.session_epoch {
                        continue;
                    }
                    self.state.busy = false;
                    self.state.error_banner = None;
                    self.state.status_banner = Some(message);
                }
                UiEvent::Error { epoch, message } => {
                    if epoch != self.session_epoch {
                        continue;
                    }
                    self.state.busy = false;
                    self.state.error_banner = Some(message);
                }
                UiEvent::SessionExpired { epoch } => {
                    if epoch != self.session_epoch {
                        continue;
                    }
                    self.session_epoch += 1;
                    self.stop_ws();
                    let _ = ClientCredentials::remove(&default_client_config_dir());
                    self.state.clear_session();
                    self.state.error_banner = Some("Session expired. Please sign in again.".to_string());
                    self.state.busy = false;
                }
            }
        }
        self.tray.update_badge(self.state.tray_badge());
        had_events
    }

    fn start_ws(&mut self) {
        self.stop_ws();
        let Some(token) = self.state.access_token.clone() else {
            return;
        };
        let epoch = self.session_epoch;
        let (shutdown_tx, shutdown_rx) = watch::channel(false);
        let (conn_tx, mut conn_rx) = watch::channel(false);
        self.ws_shutdown = Some(shutdown_tx);
        let cfg = WsClientConfig::new(self.state.server_url.clone(), WsAuth::Bearer(token));
        let ui_tx = self.tx.clone();
        self.runtime.spawn(async move {
            let (ws_tx, mut ws_rx) = tokio::sync::mpsc::channel(128);
            let fwd_tx = ui_tx.clone();
            let fwd = tokio::spawn(async move {
                while let Some(env) = ws_rx.recv().await {
                    if fwd_tx.send(UiEvent::WsEnvelope { epoch, env }).is_err() {
                        break;
                    }
                }
            });
            let status_tx = ui_tx.clone();
            let status_task = tokio::spawn(async move {
                while conn_rx.changed().await.is_ok() {
                    let connected = *conn_rx.borrow();
                    if status_tx
                        .send(UiEvent::WsConnected { epoch, connected })
                        .is_err()
                    {
                        break;
                    }
                }
            });
            WsClient::new(cfg)
                .run_with_status(ws_tx, shutdown_rx, Some(conn_tx))
                .await;
            let _ = fwd.await;
            status_task.abort();
        });
    }

    fn stop_ws(&mut self) {
        if let Some(tx) = self.ws_shutdown.take() {
            let _ = tx.send(true);
        }
        self.state.ws_connected = false;
    }

    fn do_login(&mut self) {
        let server_url = self.state.server_url.trim().to_string();
        let username = self.state.username_input.trim().to_string();
        let password = self.state.password_input.clone();
        if username.is_empty() || password.is_empty() {
            self.state.error_banner = Some("Username and password are required.".to_string());
            return;
        }
        self.state.busy = true;
        self.state.error_banner = None;
        let epoch = self.session_epoch;
        let tx = self.tx.clone();
        self.runtime.spawn(async move {
            let api = match ApiClient::new(&server_url) {
                Ok(a) => a,
                Err(e) => {
                    let _ = tx.send(UiEvent::Error { epoch, message: e.to_string() });
                    return;
                }
            };
            match api
                .login(&LoginRequest {
                    username,
                    password,
                    device_name: Some("NetworkMonitor Desktop".to_string()),
                })
                .await
            {
                Ok(auth) => {
                    let _ = tx.send(UiEvent::LoginOk {
                        server_url: api.base_url().to_string(),
                        access_token: auth.access_token,
                        refresh_token: auth.refresh_token,
                        user: auth.user,
                    });
                }
                Err(e) => {
                    let _ = tx.send(UiEvent::Error { epoch, message: e.to_string() });
                }
            }
        });
    }

    fn do_logout(&mut self) {
        let server_url = self.state.server_url.clone();
        let bearer = self.state.access_token.clone();
        let refresh = self.state.refresh_token.clone();

        // Immediately advance epoch, stop WS, wipe local credentials & clear state before awaiting network logout
        self.session_epoch += 1;
        self.stop_ws();
        let _ = ClientCredentials::remove(&default_client_config_dir());
        self.state.clear_session();

        self.runtime.spawn(async move {
            if let Ok(api) = ApiClient::new(&server_url) {
                let _ = api
                    .logout(bearer.as_deref(), &LogoutRequest { refresh_token: refresh })
                    .await;
            }
        });
    }

    fn poll_daemon_status(&mut self) {
        self.last_daemon_poll = std::time::Instant::now();
        let tx = self.tx.clone();
        self.runtime.spawn(async move {
            let client = IpcClient::default_client();
            let status = client.send(&IpcCommand::Status).await.ok().and_then(|r| r.status);
            let _ = tx.send(UiEvent::Daemon(status));
        });
    }

    fn refresh_all(&mut self) {
        let Some(token) = self.state.access_token.clone() else {
            return;
        };
        let refresh_tok = self.state.refresh_token.clone();
        let server_url = self.state.server_url.clone();
        let epoch = self.session_epoch;
        let tx = self.tx.clone();
        self.state.busy = true;
        self.runtime.spawn(async move {
            let api = match ApiClient::new(&server_url) {
                Ok(a) => a,
                Err(e) => {
                    let _ = tx.send(UiEvent::Error { epoch, message: e.to_string() });
                    return;
                }
            };
            if let Ok(h) = api.health().await {
                let _ = tx.send(UiEvent::Health(h));
            }
            let mut active_token = token;
            let devices = match api.my_devices(&active_token).await {
                Ok(d) => d,
                Err(e) if e.is_unauthorized() => {
                    if let Some(rt) = refresh_tok {
                        match api
                            .refresh(&netmon_core::RefreshRequest {
                                refresh_token: rt,
                                device_name: Some("NetworkMonitor Desktop".to_string()),
                            })
                            .await
                        {
                            Ok(auth) => {
                                active_token = auth.access_token.clone();
                                let _ = tx.send(UiEvent::TokenRefreshed {
                                    epoch,
                                    access_token: auth.access_token,
                                    refresh_token: auth.refresh_token,
                                    user: auth.user,
                                });
                                match api.my_devices(&active_token).await {
                                    Ok(d) => d,
                                    Err(err) => {
                                        let _ = tx.send(UiEvent::Error { epoch, message: err.to_string() });
                                        return;
                                    }
                                }
                            }
                            Err(err) if err.is_unauthorized() || err.is_forbidden() => {
                                let _ = tx.send(UiEvent::SessionExpired { epoch });
                                return;
                            }
                            Err(err) => {
                                let _ = tx.send(UiEvent::Error { epoch, message: err.to_string() });
                                return;
                            }
                        }
                    } else {
                        let _ = tx.send(UiEvent::SessionExpired { epoch });
                        return;
                    }
                }
                Err(e) => {
                    let _ = tx.send(UiEvent::Error { epoch, message: e.to_string() });
                    return;
                }
            };
            let rules = match api.list_rules(&active_token).await {
                Ok(r) => r,
                Err(e) => {
                    let _ = tx.send(UiEvent::Error { epoch, message: e.to_string() });
                    return;
                }
            };
            let presets = match api.list_presets(&active_token).await {
                Ok(p) => p,
                Err(e) => {
                    let _ = tx.send(UiEvent::Error { epoch, message: e.to_string() });
                    return;
                }
            };
            let traffic = match api.recent_traffic(&active_token, None, None, 200).await {
                Ok(t) => t,
                Err(e) => {
                    let _ = tx.send(UiEvent::Error { epoch, message: e.to_string() });
                    return;
                }
            };
            let _ = tx.send(UiEvent::Snapshot {
                epoch,
                devices,
                rules,
                presets,
                traffic,
            });
        });
        self.poll_daemon_status();
    }

    fn submit_rule(
        &mut self,
        pattern: String,
        action: RuleAction,
        duration_minutes: Option<i32>,
    ) {
        let Some(token) = self.state.access_token.clone() else {
            return;
        };
        let server_url = self.state.server_url.clone();
        let scope = self.state.default_rule_scope();
        let device_id = if scope == RuleScope::Device {
            self.state.selected_device_id
        } else {
            None
        };
        let epoch = self.session_epoch;
        let tx = self.tx.clone();
        self.state.busy = true;
        self.runtime.spawn(async move {
            let api = match ApiClient::new(&server_url) {
                Ok(a) => a,
                Err(e) => {
                    let _ = tx.send(UiEvent::Error { epoch, message: e.to_string() });
                    return;
                }
            };
            let req = CreateRuleRequest {
                pattern: pattern.clone(),
                match_type: DomainMatchType::Wildcard,
                action,
                scope,
                device_id,
                duration_minutes,
                note: Some("From netmon-ui".to_string()),
            };
            match api.create_rule(&token, &req).await {
                Ok(CreateRuleOutcome::Created(r)) => {
                    let _ = tx.send(UiEvent::Status {
                        epoch,
                        message: format!("Rule applied: {} ({})", r.pattern, r.action),
                    });
                    if let (Ok(devices), Ok(rules), Ok(presets), Ok(traffic)) = (
                        api.my_devices(&token).await,
                        api.list_rules(&token).await,
                        api.list_presets(&token).await,
                        api.recent_traffic(&token, None, None, 200).await,
                    ) {
                        let _ = tx.send(UiEvent::Snapshot {
                            epoch,
                            devices,
                            rules,
                            presets,
                            traffic,
                        });
                    }
                }
                Ok(CreateRuleOutcome::PendingApproval(a)) => {
                    let _ = tx.send(UiEvent::Status {
                        epoch,
                        message: format!("Approval request sent for {} (status: {})", a.domain, a.status),
                    });
                }
                Err(e) => {
                    let _ = tx.send(UiEvent::Error { epoch, message: e.to_string() });
                }
            }
        });
    }

    fn delete_rule(&mut self, rule_id: Uuid) {
        let Some(token) = self.state.access_token.clone() else {
            return;
        };
        let server_url = self.state.server_url.clone();
        let epoch = self.session_epoch;
        let tx = self.tx.clone();
        self.runtime.spawn(async move {
            let api = match ApiClient::new(&server_url) {
                Ok(a) => a,
                Err(e) => {
                    let _ = tx.send(UiEvent::Error { epoch, message: e.to_string() });
                    return;
                }
            };
            match api.delete_rule(&token, rule_id).await {
                Ok(()) => {
                    let _ = tx.send(UiEvent::Status {
                        epoch,
                        message: "Rule deleted".to_string(),
                    });
                    if let (Ok(devices), Ok(rules), Ok(presets), Ok(traffic)) = (
                        api.my_devices(&token).await,
                        api.list_rules(&token).await,
                        api.list_presets(&token).await,
                        api.recent_traffic(&token, None, None, 200).await,
                    ) {
                        let _ = tx.send(UiEvent::Snapshot {
                            epoch,
                            devices,
                            rules,
                            presets,
                            traffic,
                        });
                    }
                }
                Err(e) => {
                    let _ = tx.send(UiEvent::Error { epoch, message: e.to_string() });
                }
            }
        });
    }

    fn toggle_preset(&mut self, preset_key: String, enabled: bool) {
        let Some(token) = self.state.access_token.clone() else {
            return;
        };
        let server_url = self.state.server_url.clone();
        let scope = self.state.default_rule_scope();
        let device_id = if scope == RuleScope::Device {
            self.state.selected_device_id
        } else {
            None
        };
        let epoch = self.session_epoch;
        let tx = self.tx.clone();
        self.runtime.spawn(async move {
            let api = match ApiClient::new(&server_url) {
                Ok(a) => a,
                Err(e) => {
                    let _ = tx.send(UiEvent::Error { epoch, message: e.to_string() });
                    return;
                }
            };
            let req = TogglePresetRequest {
                enabled,
                scope,
                device_id,
                duration_minutes: None,
            };
            match api.toggle_preset(&token, &preset_key, &req).await {
                Ok(resp) => {
                    let _ = tx.send(UiEvent::Status {
                        epoch,
                        message: format!(
                            "Preset '{}' {} ({} domains)",
                            resp.preset,
                            if resp.enabled { "enabled" } else { "disabled" },
                            resp.count
                        ),
                    });
                    if let (Ok(devices), Ok(rules), Ok(presets), Ok(traffic)) = (
                        api.my_devices(&token).await,
                        api.list_rules(&token).await,
                        api.list_presets(&token).await,
                        api.recent_traffic(&token, None, None, 200).await,
                    ) {
                        let _ = tx.send(UiEvent::Snapshot {
                            epoch,
                            devices,
                            rules,
                            presets,
                            traffic,
                        });
                    }
                }
                Err(e) => {
                    let _ = tx.send(UiEvent::Error { epoch, message: e.to_string() });
                }
            }
        });
    }

    fn render_login(&mut self, ui: &mut egui::Ui) {
        ui.vertical_centered(|ui| {
            ui.add_space(60.0);
            ui.heading(RichText::new("NetworkMonitor NOC").size(28.0).strong());
            ui.label(
                RichText::new("DNS Gatekeeper & Anti-Bypass Control Plane")
                    .color(Color32::from_gray(165)),
            );
            ui.add_space(24.0);

            egui::Frame::group(ui.style())
                .inner_margin(egui::Margin::same(20.0))
                .show(ui, |ui| {
                    ui.set_max_width(380.0);
                    ui.label("Server URL");
                    ui.add(
                        egui::TextEdit::singleline(&mut self.state.server_url)
                            .desired_width(f32::INFINITY),
                    );
                    ui.add_space(8.0);
                    ui.label("Username");
                    ui.add(
                        egui::TextEdit::singleline(&mut self.state.username_input)
                            .desired_width(f32::INFINITY),
                    );
                    ui.add_space(8.0);
                    ui.label("Password");
                    let pw_resp = ui.add(
                        egui::TextEdit::singleline(&mut self.state.password_input)
                            .password(true)
                            .desired_width(f32::INFINITY),
                    );
                    ui.add_space(14.0);

                    let submit = !self.state.busy
                        && (ui
                            .add(egui::Button::new("Sign In").min_size(Vec2::new(140.0, 32.0)))
                            .clicked()
                            || (pw_resp.lost_focus()
                                && ui.input(|i| i.key_pressed(egui::Key::Enter))));

                    if submit {
                        self.do_login();
                    }

                    if let Some(err) = &self.state.error_banner {
                        ui.add_space(8.0);
                        ui.colored_label(Color32::from_rgb(248, 113, 113), err);
                    }
                });
        });
    }

    fn render_live_feed(&mut self, ui: &mut egui::Ui) {
        ui.horizontal(|ui| {
            ui.heading("Live DNS Feed");
            ui.label(
                RichText::new(format!(
                    "({}/{})",
                    self.state.feed.len(),
                    crate::state::MAX_FEED_ITEMS
                ))
                .color(Color32::from_gray(150)),
            );
            ui.checkbox(&mut self.state.feed_denied_only, "Blocked only");
            if self.state.approval_mode() == ApprovalMode::RequestOnly {
                ui.colored_label(
                    Color32::from_rgb(251, 191, 36),
                    "Request-Only account (Admin approval required)",
                );
            }
        });
        ui.separator();

        let buttons = self.state.feed_action_buttons();
        let mut pending_action: Option<(String, RuleAction, Option<i32>)> = None;

        ScrollArea::vertical().auto_shrink([false, false]).show(ui, |ui| {
            for entry in &self.state.feed {
                let is_denied = entry.action_taken.eq_ignore_ascii_case("Deny");
                if self.state.feed_denied_only && !is_denied {
                    continue;
                }
                let badge_color = if is_denied {
                    Color32::from_rgb(239, 68, 68)
                } else {
                    Color32::from_rgb(34, 197, 94)
                };

                egui::Frame::group(ui.style()).show(ui, |ui| {
                    ui.horizontal(|ui| {
                        ui.colored_label(badge_color, if is_denied { "DENY" } else { "ALLOW" });
                        ui.label(RichText::new(&entry.domain).strong());
                        ui.label(
                            RichText::new(format!(
                                "{}  {}ms  {}",
                                entry.query_type, entry.latency_ms, entry.client_ip
                            ))
                            .color(Color32::from_gray(145)),
                        );

                        ui.with_layout(egui::Layout::right_to_left(egui::Align::Center), |ui| {
                            if is_denied {
                                for btn in buttons.iter().rev() {
                                    if ui.button(btn.label).clicked() {
                                        pending_action = Some((
                                            entry.domain.clone(),
                                            RuleAction::Allow,
                                            btn.duration_minutes,
                                        ));
                                    }
                                }
                            } else if ui.small_button("Deny").clicked() {
                                pending_action =
                                    Some((entry.domain.clone(), RuleAction::Deny, None));
                            }
                        });
                    });
                });
            }
        });

        if let Some((domain, action, dur)) = pending_action {
            self.submit_rule(domain, action, dur);
        }
    }

    fn render_devices(&mut self, ui: &mut egui::Ui) {
        ui.heading("Devices & Local Daemon Status");
        ui.separator();

        egui::Frame::group(ui.style()).show(ui, |ui| {
            ui.horizontal(|ui| {
                ui.label(RichText::new("Local netmon-daemon:").strong());
                match &self.state.daemon_status {
                    Some(ds) => {
                        let color = if ds.firewall_active && ds.dns_locked {
                            Color32::from_rgb(34, 197, 94)
                        } else {
                            Color32::from_rgb(245, 158, 11)
                        };
                        ui.colored_label(
                            color,
                            format!(
                                "running={} | firewall={} | dnsLocked={} | mode={}",
                                ds.running, ds.firewall_active, ds.dns_locked, ds.master_mode
                            ),
                        );
                    }
                    None => {
                        ui.colored_label(
                            Color32::from_rgb(248, 113, 113),
                            "IPC unreachable (start netmon-daemon for local lock)",
                        );
                    }
                }
                if ui.button("Recheck").clicked() {
                    self.poll_daemon_status();
                }
            });
        });

        ui.add_space(10.0);
        let mut selected_changed: Option<Uuid> = None;
        ScrollArea::vertical().show(ui, |ui| {
            for dev in &self.state.devices {
                let selected = self.state.selected_device_id == Some(dev.id);
                egui::Frame::group(ui.style()).show(ui, |ui| {
                    ui.horizontal(|ui| {
                        if ui.selectable_label(selected, &dev.name).clicked() {
                            selected_changed = Some(dev.id);
                        }
                        ui.label(format!(
                            "mode={} | FW={} | DNS={}",
                            dev.override_mode, dev.firewall_active, dev.dns_locked
                        ));
                        if let Some(ip) = &dev.lan_ip {
                            ui.label(RichText::new(ip).color(Color32::from_gray(150)));
                        }
                        if let Some(nb) = &dev.net_bird_ip {
                            ui.label(RichText::new(format!("NB:{nb}")).color(Color32::from_rgb(96, 165, 250)));
                        }
                    });
                });
            }
        });
        if let Some(id) = selected_changed {
            self.state.selected_device_id = Some(id);
            self.persist_credentials();
        }
    }

    fn render_rules_and_presets(&mut self, ui: &mut egui::Ui) {
        ui.heading("Rules & Service Presets");
        ui.separator();

        ui.horizontal(|ui| {
            ui.label("Pattern:");
            ui.text_edit_singleline(&mut self.state.new_rule_pattern);
            egui::ComboBox::from_id_salt("rule_action_combo")
                .selected_text(self.state.new_rule_action.as_str())
                .show_ui(ui, |ui| {
                    ui.selectable_value(&mut self.state.new_rule_action, RuleAction::Allow, "Allow");
                    ui.selectable_value(&mut self.state.new_rule_action, RuleAction::Deny, "Deny");
                });
            ui.label("Min:");
            ui.add(
                egui::TextEdit::singleline(&mut self.state.new_rule_duration_minutes)
                    .desired_width(48.0),
            );
            let add_label = if self.state.new_rule_action == RuleAction::Allow
                && self.state.approval_mode() == ApprovalMode::RequestOnly
            {
                "Request Allow"
            } else {
                "Add Rule"
            };
            if ui.button(add_label).clicked() && !self.state.new_rule_pattern.trim().is_empty() {
                let dur = self
                    .state
                    .new_rule_duration_minutes
                    .trim()
                    .parse::<i32>()
                    .ok()
                    .filter(|m| *m > 0);
                let pat = self.state.new_rule_pattern.trim().to_string();
                let act = self.state.new_rule_action;
                self.state.new_rule_pattern.clear();
                self.submit_rule(pat, act, dur);
            }
        });

        ui.add_space(10.0);
        ui.label(RichText::new("Service Presets").strong());
        let mut preset_toggle: Option<(String, bool)> = None;
        ui.horizontal_wrapped(|ui| {
            for p in &self.state.presets {
                egui::Frame::group(ui.style()).show(ui, |ui| {
                    ui.vertical(|ui| {
                        ui.label(RichText::new(&p.display_name).strong());
                        ui.label(
                            RichText::new(format!("{} ({} domains)", p.category, p.domains.len()))
                                .color(Color32::from_gray(150)),
                        );
                        ui.horizontal(|ui| {
                            if ui.small_button("Enable").clicked() {
                                preset_toggle = Some((p.key.clone(), true));
                            }
                            if ui.small_button("Disable").clicked() {
                                preset_toggle = Some((p.key.clone(), false));
                            }
                        });
                    });
                });
            }
        });
        if let Some((key, enabled)) = preset_toggle {
            self.toggle_preset(key, enabled);
        }

        ui.add_space(12.0);
        ui.label(RichText::new("Active Rules").strong());
        let mut to_delete: Option<Uuid> = None;
        ScrollArea::vertical().show(ui, |ui| {
            for rule in &self.state.rules {
                ui.horizontal(|ui| {
                    ui.label(RichText::new(&rule.action).strong());
                    ui.label(&rule.pattern);
                    ui.label(RichText::new(&rule.scope).color(Color32::from_gray(150)));
                    if rule.can_delete && ui.small_button("Delete").clicked() {
                        to_delete = Some(rule.id);
                    }
                });
            }
        });
        if let Some(id) = to_delete {
            self.delete_rule(id);
        }
    }

    fn render_settings(&mut self, ui: &mut egui::Ui) {
        ui.heading("Settings & Account");
        ui.separator();
        ui.label(format!("Server: {}", self.state.server_url));
        if let Some(user) = &self.state.user {
            ui.label(format!(
                "User: {} | Role: {} | CanSelfApprove: {}",
                user.username, user.role, user.can_self_approve
            ));
        }
        ui.label(format!(
            "WebSocket live stream: {}",
            if self.state.ws_connected {
                "connected"
            } else {
                "connecting..."
            }
        ));
        ui.add_space(14.0);
        if ui.button("Sign Out").clicked() {
            self.do_logout();
        }
    }
}

impl eframe::App for NetMonApp {
    fn update(&mut self, ctx: &egui::Context, _frame: &mut eframe::Frame) {
        let had_events = self.drain_events();
        if self.state.is_authenticated()
            && self.last_daemon_poll.elapsed() >= std::time::Duration::from_secs(30)
        {
            self.poll_daemon_status();
        }
        if had_events || self.state.busy {
            ctx.request_repaint_after(std::time::Duration::from_millis(250));
        } else if self.state.is_authenticated() {
            ctx.request_repaint_after(std::time::Duration::from_secs(2));
        }

        if !self.state.is_authenticated() {
            egui::CentralPanel::default().show(ctx, |ui| self.render_login(ui));
            return;
        }

        egui::TopBottomPanel::top("top_bar").show(ctx, |ui| {
            ui.horizontal(|ui| {
                let dot_color = match self.state.tray_badge() {
                    TrayBadge::ConnectedLocked => Color32::from_rgb(34, 197, 94),
                    TrayBadge::MonitorOrBypass => Color32::from_rgb(245, 158, 11),
                    TrayBadge::LockdownOrDisconnected => Color32::from_rgb(239, 68, 68),
                };
                ui.colored_label(dot_color, "●");
                ui.label(RichText::new("NetworkMonitor").strong());
                ui.label(format!("Mode: {}", self.state.master_mode));
                ui.separator();
                ui.selectable_value(&mut self.state.active_tab, AppTab::LiveFeed, "Live Feed");
                ui.selectable_value(&mut self.state.active_tab, AppTab::Devices, "Devices");
                ui.selectable_value(&mut self.state.active_tab, AppTab::Rules, "Rules & Presets");
                ui.selectable_value(&mut self.state.active_tab, AppTab::Settings, "Settings");
                ui.with_layout(egui::Layout::right_to_left(egui::Align::Center), |ui| {
                    if ui.button("Refresh").clicked() {
                        self.refresh_all();
                    }
                });
            });
        });

        if self.state.status_banner.is_some() || self.state.error_banner.is_some() {
            egui::TopBottomPanel::bottom("status_bar").show(ctx, |ui| {
                if let Some(err) = &self.state.error_banner {
                    ui.colored_label(Color32::from_rgb(248, 113, 113), err);
                } else if let Some(msg) = &self.state.status_banner {
                    ui.colored_label(Color32::from_rgb(74, 222, 128), msg);
                }
            });
        }

        egui::CentralPanel::default().show(ctx, |ui| match self.state.active_tab {
            AppTab::LiveFeed => self.render_live_feed(ui),
            AppTab::Devices => self.render_devices(ui),
            AppTab::Rules => self.render_rules_and_presets(ui),
            AppTab::Settings => self.render_settings(ui),
        });
    }
}

fn apply_dark_noc_theme(ctx: &egui::Context) {
    let mut visuals = egui::Visuals::dark();
    visuals.window_fill = Color32::from_rgb(15, 23, 42);
    visuals.panel_fill = Color32::from_rgb(15, 23, 42);
    visuals.faint_bg_color = Color32::from_rgb(30, 41, 59);
    ctx.set_visuals(visuals);
}
