use chrono::Utc;
use netmon_core::*;
use serde_json::json;
use uuid::Uuid;
use wiremock::matchers::{header, method, path, query_param};
use wiremock::{Mock, MockServer, ResponseTemplate};

#[test]
fn request_enums_serialize_as_contract_strings() {
    let enroll = CliEnrollRequest {
        setup_key: "nm_sk_abc".to_string(),
        hostname: "media-server-01".to_string(),
        display_name: Some("Media Server".to_string()),
        lan_ip: Some("192.0.2.50".to_string()),
        net_bird_ip: Some("100.64.0.50".to_string()),
        os_type: OsType::Linux,
        os_version: Some("Ubuntu 24.04".to_string()),
        agent_version: Some("0.1.0".to_string()),
    };
    let v = serde_json::to_value(&enroll).unwrap();
    assert_eq!(v["setupKey"], "nm_sk_abc");
    assert_eq!(v["displayName"], "Media Server");
    assert_eq!(v["lanIp"], "192.0.2.50");
    assert_eq!(v["netBirdIp"], "100.64.0.50");
    assert_eq!(v["osType"], "Linux");
    assert_eq!(v["osVersion"], "Ubuntu 24.04");
    assert_eq!(v["agentVersion"], "0.1.0");

    let reg = RegisterDeviceRequest {
        name: "Alice MBP".to_string(),
        hostname: Some("alice-mbp.local".to_string()),
        lan_ip: Some("192.0.2.42".to_string()),
        net_bird_ip: Some("100.64.0.12".to_string()),
        os_type: OsType::MacOS,
        os_version: Some("15.2".to_string()),
        client_kind: ClientKind::DesktopAgent,
        agent_version: Some("0.1.0".to_string()),
    };
    let rv = serde_json::to_value(&reg).unwrap();
    assert_eq!(rv["osType"], "MacOS");
    assert_eq!(rv["clientKind"], "DesktopAgent");

    let rule = CreateRuleRequest {
        pattern: "example.com".to_string(),
        match_type: DomainMatchType::Wildcard,
        action: RuleAction::Allow,
        scope: RuleScope::Device,
        device_id: Some(Uuid::nil()),
        duration_minutes: Some(60),
        note: Some("Temporary".to_string()),
    };
    let rlv = serde_json::to_value(&rule).unwrap();
    assert_eq!(rlv["matchType"], "Wildcard");
    assert_eq!(rlv["action"], "Allow");
    assert_eq!(rlv["scope"], "Device");
    assert_eq!(rlv["durationMinutes"], 60);

    // Deserializer still accepts both string and integer forms for backward compatibility
    assert_eq!(
        serde_json::from_value::<OsType>(json!("Linux")).unwrap(),
        OsType::Linux
    );
    assert_eq!(
        serde_json::from_value::<OsType>(json!(3)).unwrap(),
        OsType::Linux
    );
}

#[test]
fn deserializes_all_contract_dtos_in_camel_case() {
    let id = Uuid::new_v4();
    let now = Utc::now().to_rfc3339();

    let health: HealthResponse = serde_json::from_value(json!({
        "status": "ok",
        "masterMode": "Strict",
        "dnsEnabled": true,
        "dnsPort": 53,
        "serverTimeUtc": now
    }))
    .unwrap();
    assert_eq!(health.master_mode, "Strict");

    let auth: AuthResponse = serde_json::from_value(json!({
        "accessToken": "jwt",
        "expiresInSeconds": 900,
        "refreshToken": "rt",
        "user": { "id": id, "username": "alice", "role": "User", "canSelfApprove": true }
    }))
    .unwrap();
    assert!(auth.user.can_self_approve);
    assert!(auth.user.is_active);

    let me: UserProfile = serde_json::from_value(json!({
        "id": id, "username": "alice", "role": "User", "canSelfApprove": false, "isActive": true
    }))
    .unwrap();
    assert!(!me.can_self_approve);

    let dev: DeviceDto = serde_json::from_value(json!({
        "id": id,
        "name": "Alice MacBook",
        "hostname": "alice-mbp.local",
        "lanIp": "192.0.2.42",
        "netBirdIp": "100.64.0.12",
        "osType": "MacOS",
        "osVersion": "15.2",
        "clientKind": "DesktopAgent",
        "agentVersion": "0.1.0",
        "firewallActive": true,
        "dnsLocked": true,
        "overrideMode": "Strict",
        "maintenanceBypassUntilUtc": null,
        "isManagedAgent": true,
        "lastSeenUtc": now
    }))
    .unwrap();
    assert!(dev.firewall_active && dev.dns_locked);

    let preset: ServicePresetDto = serde_json::from_value(json!({
        "key": "debian-ubuntu-apt",
        "displayName": "Debian / Ubuntu APT",
        "category": "Server",
        "description": "Package updates",
        "domains": ["deb.debian.org", "security.ubuntu.com"]
    }))
    .unwrap();
    assert_eq!(preset.domains.len(), 2);

    let traffic: TrafficLogDto = serde_json::from_value(json!({
        "id": 42,
        "timestampUtc": now,
        "clientIp": "192.0.2.50",
        "deviceId": id,
        "domain": "ads.example.com",
        "queryType": "A",
        "actionTaken": "Deny",
        "reason": "DefaultDeny",
        "matchedRuleId": null,
        "latencyMs": 1.85
    }))
    .unwrap();
    assert_eq!(traffic.action_taken, "Deny");
    assert!((traffic.latency_ms - 1.85).abs() < f64::EPSILON);

    let ws_dns: DnsQueryPayload = serde_json::from_value(json!({
        "clientIp": "192.0.2.50",
        "domain": "ads.example.com",
        "queryType": "A",
        "actionTaken": "Deny",
        "reason": "default_deny",
        "latencyMs": 0.42
    }))
    .unwrap();
    assert!((ws_dns.latency_ms - 0.42).abs() < f64::EPSILON);

    let env: WsEnvelope = serde_json::from_value(json!({
        "type": "command.set_enforcement",
        "timestampUtc": now,
        "deviceId": id,
        "ownerUserId": null,
        "payload": { "enabled": false }
    }))
    .unwrap();
    assert_eq!(env.event_type, "command.set_enforcement");
    let p: SetEnforcementPayload = serde_json::from_value(env.payload).unwrap();
    assert!(!p.enabled);

    let policy: CliPolicyResponse = serde_json::from_value(json!({
        "deviceId": id,
        "masterMode": "Strict",
        "overrideMode": "Strict",
        "maintenanceBypassUntilUtc": null,
        "enforcementEnabled": true,
        "dnsPort": 53,
        "protectedDomains": ["netbird.example.com"],
        "blockedDohHostnames": ["dns.google", "cloudflare-dns.com"],
        "activeRules": [{
            "id": id,
            "pattern": "deb.debian.org",
            "matchType": "Wildcard",
            "action": "Allow",
            "scope": "Device",
            "expiresAtUtc": null
        }]
    }))
    .unwrap();
    assert_eq!(policy.active_rules.len(), 1);
}

#[tokio::test]
async fn api_client_covers_auth_rules_and_cli_endpoints() {
    let server = MockServer::start().await;
    let client = ApiClient::new(server.uri()).unwrap();
    let user_id = Uuid::new_v4();
    let dev_id = Uuid::new_v4();
    let rule_id = Uuid::new_v4();
    let req_id = Uuid::new_v4();
    let now = Utc::now().to_rfc3339();

    Mock::given(method("GET"))
        .and(path("/api/v1/health"))
        .respond_with(ResponseTemplate::new(200).set_body_json(json!({
            "status": "ok",
            "masterMode": "Strict",
            "dnsEnabled": true,
            "dnsPort": 53,
            "serverTimeUtc": now
        })))
        .mount(&server)
        .await;

    let health = client.health().await.unwrap();
    assert_eq!(health.status, "ok");

    Mock::given(method("POST"))
        .and(path("/api/v1/auth/login"))
        .respond_with(ResponseTemplate::new(200).set_body_json(json!({
            "accessToken": "jwt-access",
            "expiresInSeconds": 900,
            "refreshToken": "opaque-refresh",
            "user": { "id": user_id, "username": "alice", "role": "User", "canSelfApprove": true }
        })))
        .mount(&server)
        .await;

    let auth = client
        .login(&LoginRequest {
            username: "alice".into(),
            password: "secret".into(),
            device_name: Some("Linux".into()),
        })
        .await
        .unwrap();
    assert_eq!(auth.access_token, "jwt-access");

    // 201 Created rule
    Mock::given(method("POST"))
        .and(path("/api/v1/rules"))
        .and(header("authorization", "Bearer jwt-access"))
        .respond_with(ResponseTemplate::new(201).set_body_json(json!({
            "id": rule_id,
            "pattern": "docs.example.com",
            "matchType": "Wildcard",
            "action": "Allow",
            "scope": "Device",
            "deviceId": dev_id,
            "userId": null,
            "expiresAtUtc": null
        })))
        .up_to_n_times(1)
        .mount(&server)
        .await;

    let req = CreateRuleRequest {
        pattern: "docs.example.com".into(),
        match_type: DomainMatchType::Wildcard,
        action: RuleAction::Allow,
        scope: RuleScope::Device,
        device_id: Some(dev_id),
        duration_minutes: Some(60),
        note: None,
    };
    match client.create_rule("jwt-access", &req).await.unwrap() {
        CreateRuleOutcome::Created(r) => assert_eq!(r.id, rule_id),
        other => panic!("expected Created, got {other:?}"),
    }

    // 202 Accepted pending approval
    Mock::given(method("POST"))
        .and(path("/api/v1/rules"))
        .and(header("authorization", "Bearer jwt-request-only"))
        .respond_with(ResponseTemplate::new(202).set_body_json(json!({
            "requestId": req_id,
            "status": "Pending",
            "domain": "game.example.com",
            "deviceId": dev_id
        })))
        .mount(&server)
        .await;

    match client
        .create_rule("jwt-request-only", &req)
        .await
        .unwrap()
    {
        CreateRuleOutcome::PendingApproval(a) => {
            assert_eq!(a.request_id, req_id);
            assert_eq!(a.status, "Pending");
        }
        other => panic!("expected PendingApproval, got {other:?}"),
    }

    // 403 Forbidden hard block
    Mock::given(method("POST"))
        .and(path("/api/v1/rules"))
        .and(header("authorization", "Bearer jwt-blocked"))
        .respond_with(ResponseTemplate::new(403).set_body_json(json!({
            "error": "Domain is hard-blocked by Admin rule."
        })))
        .mount(&server)
        .await;

    let err = client.create_rule("jwt-blocked", &req).await.unwrap_err();
    assert!(err.is_forbidden());

    // Traffic recent query params clamped
    Mock::given(method("GET"))
        .and(path("/api/v1/traffic/recent"))
        .and(query_param("limit", "500"))
        .and(query_param("action", "Deny"))
        .respond_with(ResponseTemplate::new(200).set_body_json(json!([])))
        .mount(&server)
        .await;

    let logs = client
        .recent_traffic("jwt-access", None, Some(RuleAction::Deny), 9999)
        .await
        .unwrap();
    assert!(logs.is_empty());

    // CLI enroll -> heartbeat -> policy
    Mock::given(method("POST"))
        .and(path("/api/v1/cli/enroll"))
        .respond_with(ResponseTemplate::new(201).set_body_json(json!({
            "deviceId": dev_id,
            "deviceToken": "nm_dt_12345",
            "name": "Media Server",
            "overrideMode": "Strict",
            "dnsServer": "192.0.2.10",
            "dnsPort": 53,
            "appliedPresets": ["debian-ubuntu-apt", "ntp-time"]
        })))
        .mount(&server)
        .await;

    let enrolled = client
        .cli_enroll(&CliEnrollRequest {
            setup_key: "nm_sk_test".into(),
            hostname: "media-server-01".into(),
            display_name: Some("Media Server".into()),
            lan_ip: Some("192.0.2.50".into()),
            net_bird_ip: None,
            os_type: OsType::Linux,
            os_version: Some("Ubuntu 24.04".into()),
            agent_version: Some("0.1.0".into()),
        })
        .await
        .unwrap();
    assert_eq!(enrolled.device_token, "nm_dt_12345");

    Mock::given(method("POST"))
        .and(path("/api/v1/cli/heartbeat"))
        .and(header("x-device-token", "nm_dt_12345"))
        .respond_with(ResponseTemplate::new(200).set_body_json(json!({
            "ok": true,
            "serverTimeUtc": now
        })))
        .mount(&server)
        .await;

    let hb = client
        .cli_heartbeat(
            "nm_dt_12345",
            &CliHeartbeatRequest {
                lan_ip: Some("192.0.2.50".into()),
                net_bird_ip: None,
                agent_version: Some("0.1.0".into()),
                firewall_active: true,
                dns_locked: true,
            },
        )
        .await
        .unwrap();
    assert!(hb.ok);

    Mock::given(method("GET"))
        .and(path("/api/v1/cli/policy"))
        .and(header("x-device-token", "nm_dt_12345"))
        .respond_with(ResponseTemplate::new(200).set_body_json(json!({
            "deviceId": dev_id,
            "masterMode": "Strict",
            "overrideMode": "Strict",
            "maintenanceBypassUntilUtc": null,
            "enforcementEnabled": true,
            "dnsPort": 53,
            "protectedDomains": ["netbird.example.com"],
            "blockedDohHostnames": ["dns.google"],
            "activeRules": []
        })))
        .mount(&server)
        .await;

    let policy = client.cli_policy("nm_dt_12345").await.unwrap();
    assert!(policy.enforcement_enabled);
    assert_eq!(policy.dns_port, 53);
}

#[tokio::test]
async fn api_client_refuses_plaintext_remote_and_does_not_follow_redirects() {
    assert!(ApiClient::new("http://192.0.2.10:8080").is_err());
    assert!(ApiClient::new("https://user:pass@192.0.2.10").is_err());
    assert!(ApiClient::new("https://192.0.2.10?foo=bar").is_err());
    assert!(ApiClient::new_with_options("http://192.0.2.10:8080", true).is_ok());

    let origin = MockServer::start().await;
    let trap = MockServer::start().await;

    Mock::given(method("GET"))
        .and(path("/api/v1/cli/policy"))
        .respond_with(
            ResponseTemplate::new(307)
                .insert_header("location", format!("{}/steal", trap.uri())),
        )
        .mount(&origin)
        .await;

    Mock::given(method("GET"))
        .and(path("/steal"))
        .respond_with(ResponseTemplate::new(200))
        .expect(0)
        .mount(&trap)
        .await;

    let client = ApiClient::new(origin.uri()).unwrap();
    let err = client.cli_policy("nm_dt_secret").await.unwrap_err();
    match err {
        ApiError::Http { status, .. } => assert_eq!(status.as_u16(), 307),
        other => panic!("expected 307 redirect error without following, got {other:?}"),
    }
}
