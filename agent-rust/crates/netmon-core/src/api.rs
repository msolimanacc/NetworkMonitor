use std::net::IpAddr;
use std::str::FromStr;
use std::time::Duration;

use reqwest::{redirect::Policy, Client, Response, StatusCode};
use serde::de::DeserializeOwned;
use thiserror::Error;
use url::Url;
use uuid::Uuid;

use crate::models::*;

#[derive(Debug, Error)]
pub enum ApiError {
    #[error("HTTP transport error: {0}")]
    Transport(#[from] reqwest::Error),

    #[error("Server returned {status}: {message}")]
    Http { status: StatusCode, message: String },

    #[error("Failed to decode JSON response: {0}")]
    Decode(String),

    #[error("Invalid server URL: {0}")]
    InvalidUrl(String),
}

impl ApiError {
    pub fn is_unauthorized(&self) -> bool {
        matches!(
            self,
            ApiError::Http {
                status: StatusCode::UNAUTHORIZED,
                ..
            }
        )
    }

    pub fn is_forbidden(&self) -> bool {
        matches!(
            self,
            ApiError::Http {
                status: StatusCode::FORBIDDEN,
                ..
            }
        )
    }
}

#[derive(Debug, Clone, PartialEq, Eq)]
pub enum CreateRuleOutcome {
    Created(DnsRuleDto),
    PendingApproval(ApprovalRequestDto),
}

/// Returns true if the URL host is strictly loopback (`localhost`, `127.0.0.1`, `::1`).
pub fn is_loopback_host(url: &Url) -> bool {
    match url.host_str() {
        Some(h) if h.eq_ignore_ascii_case("localhost") => true,
        Some(h) => {
            let trimmed = h.trim_start_matches('[').trim_end_matches(']');
            IpAddr::from_str(trimmed)
                .map(|ip| ip.is_loopback())
                .unwrap_or(false)
        }
        None => false,
    }
}

#[derive(Debug, Clone)]
pub struct ApiClient {
    base_url: String,
    allow_insecure_http: bool,
    http: Client,
}

impl ApiClient {
    pub fn new(base_url: impl Into<String>) -> Result<Self, ApiError> {
        Self::new_with_options(base_url, false)
    }

    pub fn new_with_options(
        base_url: impl Into<String>,
        allow_insecure_http: bool,
    ) -> Result<Self, ApiError> {
        let raw = base_url.into();
        let parsed = Url::parse(raw.trim())
            .map_err(|e| ApiError::InvalidUrl(format!("invalid URL '{raw}': {e}")))?;

        match parsed.scheme() {
            "https" => {}
            "http" => {
                if !is_loopback_host(&parsed) && !allow_insecure_http {
                    return Err(ApiError::InvalidUrl(
                        "Plaintext http:// to non-loopback hosts is refused by default. Use https:// or explicitly pass allow_insecure_http.".to_string(),
                    ));
                }
                if !is_loopback_host(&parsed) {
                    tracing::warn!(url = %parsed, "Allowing insecure plaintext HTTP transport (credentials/commands are NOT encrypted by TLS)");
                }
            }
            other => {
                return Err(ApiError::InvalidUrl(format!(
                    "URL scheme must be https or http (got '{other}')"
                )));
            }
        }

        if parsed.host_str().is_none() {
            return Err(ApiError::InvalidUrl("URL must include a host".to_string()));
        }
        if !parsed.username().is_empty() || parsed.password().is_some() {
            return Err(ApiError::InvalidUrl(
                "URL must not contain embedded user credentials".to_string(),
            ));
        }
        if parsed.query().is_some() || parsed.fragment().is_some() {
            return Err(ApiError::InvalidUrl(
                "Base server URL must not contain query parameters or fragments".to_string(),
            ));
        }

        let normalized = parsed.as_str().trim_end_matches('/').to_string();

        // Disable automatic redirects so custom sensitive headers (e.g., X-Device-Token) can never leak cross-origin
        let http = Client::builder()
            .redirect(Policy::none())
            .timeout(Duration::from_secs(15))
            .connect_timeout(Duration::from_secs(5))
            .build()?;

        Ok(Self {
            base_url: normalized,
            allow_insecure_http,
            http,
        })
    }

    pub fn base_url(&self) -> &str {
        &self.base_url
    }

    pub fn allow_insecure_http(&self) -> bool {
        self.allow_insecure_http
    }

    fn endpoint(&self, path: &str) -> String {
        format!("{}{path}", self.base_url)
    }

    // --- 1. Health ---

    pub async fn health(&self) -> Result<HealthResponse, ApiError> {
        let res = self
            .http
            .get(self.endpoint("/api/v1/health"))
            .send()
            .await?;
        decode_json(res).await
    }

    // --- 2. Auth ---

    pub async fn login(&self, req: &LoginRequest) -> Result<AuthResponse, ApiError> {
        let res = self
            .http
            .post(self.endpoint("/api/v1/auth/login"))
            .json(req)
            .send()
            .await?;
        decode_json(res).await
    }

    pub async fn refresh(&self, req: &RefreshRequest) -> Result<AuthResponse, ApiError> {
        let res = self
            .http
            .post(self.endpoint("/api/v1/auth/refresh"))
            .json(req)
            .send()
            .await?;
        decode_json(res).await
    }

    pub async fn logout(
        &self,
        bearer_token: Option<&str>,
        req: &LogoutRequest,
    ) -> Result<(), ApiError> {
        let mut rb = self
            .http
            .post(self.endpoint("/api/v1/auth/logout"))
            .json(req);
        if let Some(token) = bearer_token {
            rb = rb.bearer_auth(token);
        }
        let res = rb.send().await?;
        ensure_success(res).await?;
        Ok(())
    }

    pub async fn me(&self, bearer_token: &str) -> Result<UserProfile, ApiError> {
        let res = self
            .http
            .get(self.endpoint("/api/v1/auth/me"))
            .bearer_auth(bearer_token)
            .send()
            .await?;
        decode_json(res).await
    }

    // --- 3. Devices ---

    pub async fn my_devices(&self, bearer_token: &str) -> Result<Vec<DeviceDto>, ApiError> {
        let res = self
            .http
            .get(self.endpoint("/api/v1/devices/mine"))
            .bearer_auth(bearer_token)
            .send()
            .await?;
        decode_json(res).await
    }

    pub async fn register_device(
        &self,
        bearer_token: &str,
        req: &RegisterDeviceRequest,
    ) -> Result<RegisterDeviceResponse, ApiError> {
        let res = self
            .http
            .post(self.endpoint("/api/v1/devices/register"))
            .bearer_auth(bearer_token)
            .json(req)
            .send()
            .await?;
        decode_json(res).await
    }

    pub async fn device_heartbeat(
        &self,
        bearer_token: &str,
        device_id: Uuid,
        req: &HeartbeatRequest,
    ) -> Result<HeartbeatResponse, ApiError> {
        let res = self
            .http
            .post(self.endpoint(&format!("/api/v1/devices/{device_id}/heartbeat")))
            .bearer_auth(bearer_token)
            .json(req)
            .send()
            .await?;
        decode_json(res).await
    }

    // --- 4. Rules & Service Presets ---

    pub async fn list_rules(&self, bearer_token: &str) -> Result<Vec<DnsRuleDto>, ApiError> {
        let res = self
            .http
            .get(self.endpoint("/api/v1/rules"))
            .bearer_auth(bearer_token)
            .send()
            .await?;
        decode_json(res).await
    }

    pub async fn create_rule(
        &self,
        bearer_token: &str,
        req: &CreateRuleRequest,
    ) -> Result<CreateRuleOutcome, ApiError> {
        let res = self
            .http
            .post(self.endpoint("/api/v1/rules"))
            .bearer_auth(bearer_token)
            .json(req)
            .send()
            .await?;

        let status = res.status();
        match status {
            StatusCode::CREATED | StatusCode::OK => {
                let body = res.text().await?;
                let rule: DnsRuleDto = serde_json::from_str(&body)
                    .map_err(|e| ApiError::Decode(format!("{e}: {}", truncate_body(&body))))?;
                Ok(CreateRuleOutcome::Created(rule))
            }
            StatusCode::ACCEPTED => {
                let body = res.text().await?;
                let approval: ApprovalRequestDto = serde_json::from_str(&body)
                    .map_err(|e| ApiError::Decode(format!("{e}: {}", truncate_body(&body))))?;
                Ok(CreateRuleOutcome::PendingApproval(approval))
            }
            _ => Err(extract_error(res).await),
        }
    }

    pub async fn delete_rule(&self, bearer_token: &str, rule_id: Uuid) -> Result<(), ApiError> {
        let res = self
            .http
            .delete(self.endpoint(&format!("/api/v1/rules/{rule_id}")))
            .bearer_auth(bearer_token)
            .send()
            .await?;
        ensure_success(res).await?;
        Ok(())
    }

    pub async fn list_presets(
        &self,
        bearer_token: &str,
    ) -> Result<Vec<ServicePresetDto>, ApiError> {
        let res = self
            .http
            .get(self.endpoint("/api/v1/presets"))
            .bearer_auth(bearer_token)
            .send()
            .await?;
        decode_json(res).await
    }

    pub async fn toggle_preset(
        &self,
        bearer_token: &str,
        preset_key: &str,
        req: &TogglePresetRequest,
    ) -> Result<TogglePresetResponse, ApiError> {
        let mut url = Url::parse(&self.base_url)
            .map_err(|e| ApiError::InvalidUrl(e.to_string()))?;
        url.path_segments_mut()
            .map_err(|_| ApiError::InvalidUrl("URL cannot be a base".to_string()))?
            .extend(["api", "v1", "presets", preset_key, "toggle"]);

        let res = self
            .http
            .post(url)
            .bearer_auth(bearer_token)
            .json(req)
            .send()
            .await?;
        decode_json(res).await
    }

    // --- 5. Traffic Logs ---

    pub async fn recent_traffic(
        &self,
        bearer_token: &str,
        device_id: Option<Uuid>,
        action: Option<RuleAction>,
        limit: u32,
    ) -> Result<Vec<TrafficLogDto>, ApiError> {
        let clamped = limit.clamp(1, 500);
        let mut rb = self
            .http
            .get(self.endpoint("/api/v1/traffic/recent"))
            .bearer_auth(bearer_token)
            .query(&[("limit", clamped.to_string())]);

        if let Some(id) = device_id {
            rb = rb.query(&[("deviceId", id.to_string())]);
        }
        if let Some(act) = action {
            rb = rb.query(&[("action", act.as_str().to_string())]);
        }

        let res = rb.send().await?;
        decode_json(res).await
    }

    // --- 6. Headless Server CLI ---

    pub async fn cli_enroll(&self, req: &CliEnrollRequest) -> Result<CliEnrollResponse, ApiError> {
        let res = self
            .http
            .post(self.endpoint("/api/v1/cli/enroll"))
            .json(req)
            .send()
            .await?;
        decode_json(res).await
    }

    pub async fn cli_heartbeat(
        &self,
        device_token: &str,
        req: &CliHeartbeatRequest,
    ) -> Result<HeartbeatResponse, ApiError> {
        let res = self
            .http
            .post(self.endpoint("/api/v1/cli/heartbeat"))
            .header("X-Device-Token", device_token)
            .json(req)
            .send()
            .await?;
        decode_json(res).await
    }

    pub async fn cli_policy(&self, device_token: &str) -> Result<CliPolicyResponse, ApiError> {
        let res = self
            .http
            .get(self.endpoint("/api/v1/cli/policy"))
            .header("X-Device-Token", device_token)
            .send()
            .await?;
        decode_json(res).await
    }
}

fn truncate_body(body: &str) -> String {
    const MAX: usize = 512;
    if body.len() <= MAX {
        body.to_string()
    } else {
        let mut end = MAX;
        while !body.is_char_boundary(end) {
            end -= 1;
        }
        format!("{}... (truncated)", &body[..end])
    }
}

async fn ensure_success(res: Response) -> Result<Response, ApiError> {
    if res.status().is_success() {
        Ok(res)
    } else {
        Err(extract_error(res).await)
    }
}

async fn decode_json<T: DeserializeOwned>(res: Response) -> Result<T, ApiError> {
    let res = ensure_success(res).await?;
    let body = res.text().await?;
    serde_json::from_str(&body)
        .map_err(|e| ApiError::Decode(format!("{e}: {}", truncate_body(&body))))
}

async fn extract_error(res: Response) -> ApiError {
    let status = res.status();
    let body = res.text().await.unwrap_or_default();
    let message = serde_json::from_str::<serde_json::Value>(&body)
        .ok()
        .and_then(|v| {
            v.get("error")
                .or_else(|| v.get("message"))
                .and_then(|m| m.as_str())
                .map(ToOwned::to_owned)
        })
        .unwrap_or_else(|| {
            if body.trim().is_empty() {
                status
                    .canonical_reason()
                    .unwrap_or("request failed")
                    .to_string()
            } else {
                truncate_body(&body)
            }
        });
    ApiError::Http { status, message }
}
