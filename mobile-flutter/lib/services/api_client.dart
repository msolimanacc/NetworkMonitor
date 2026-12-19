import 'dart:async';
import 'dart:convert';

import 'package:http/http.dart' as http;

import '../models/api_models.dart';
import 'token_storage.dart';

/// Error thrown by [ApiClient] on non-success HTTP or transport failures.
class ApiException implements Exception {
  const ApiException(this.statusCode, this.message);

  final int statusCode;
  final String message;

  @override
  String toString() => 'ApiException($statusCode): $message';
}

/// Complete REST API client for NetworkMonitor `/api/v1/*` endpoints.
///
/// Features:
/// - Automatic single-flight JWT refresh and retry on HTTP `401`.
/// - Explicit `CreateRuleResult` mapping for `201 Created`, `202 Accepted`,
///   and `403 Forbidden`.
class ApiClient {
  ApiClient({
    required this.tokenStorage,
    http.Client? httpClient,
    String? initialBaseUrl,
    this.requestTimeout = const Duration(seconds: 12),
    this.onSessionExpired,
  })  : _http = httpClient ?? http.Client(),
        _baseUrl = normalizeBaseUrl(initialBaseUrl ?? '');

  final TokenStorage tokenStorage;
  final http.Client _http;
  final Duration requestTimeout;
  final void Function()? onSessionExpired;

  String _baseUrl;
  StoredSession? _cachedSession;
  Future<bool>? _refreshInFlight;

  String get baseUrl => _baseUrl;
  StoredSession? get currentSession => _cachedSession;

  set baseUrl(String value) {
    _baseUrl = normalizeBaseUrl(value);
  }

  static String normalizeBaseUrl(String raw) {
    var trimmed = raw.trim();
    while (trimmed.endsWith('/')) {
      trimmed = trimmed.substring(0, trimmed.length - 1);
    }
    if (trimmed.isNotEmpty &&
        !trimmed.startsWith('http://') &&
        !trimmed.startsWith('https://')) {
      trimmed = 'http://$trimmed';
    }
    return trimmed;
  }

  Future<StoredSession?> loadSession() async {
    _cachedSession = await tokenStorage.readSession();
    if (_cachedSession != null) {
      _baseUrl = normalizeBaseUrl(_cachedSession!.serverUrl);
    } else {
      final savedUrl = await tokenStorage.readServerUrl();
      if (savedUrl != null && savedUrl.isNotEmpty) {
        _baseUrl = normalizeBaseUrl(savedUrl);
      }
    }
    return _cachedSession;
  }

  Uri _uri(String path, [Map<String, String>? query]) {
    if (_baseUrl.isEmpty) {
      throw const ApiException(0, 'Server URL is not configured.');
    }
    final parsed = Uri.parse('$_baseUrl$path');
    if (query == null || query.isEmpty) return parsed;
    return parsed.replace(queryParameters: query);
  }

  Map<String, String> _jsonHeaders({String? bearer}) => {
        'Content-Type': 'application/json',
        'Accept': 'application/json',
        if (bearer != null && bearer.isNotEmpty)
          'Authorization': 'Bearer $bearer',
      };

  String _extractError(http.Response res, String fallback) {
    if (res.body.isEmpty) return fallback;
    try {
      final decoded = jsonDecode(res.body);
      if (decoded is Map<String, dynamic>) {
        final msg = decoded['error'] ?? decoded['message'] ?? decoded['title'];
        if (msg != null && msg.toString().isNotEmpty) return msg.toString();
      }
    } catch (_) {
      // Ignore non-JSON bodies and return fallback.
    }
    return fallback;
  }

  // ---------------------------------------------------------------------------
  // Health
  // ---------------------------------------------------------------------------

  Future<HealthResponse> getHealth({String? serverUrlOverride}) async {
    final target = serverUrlOverride != null
        ? Uri.parse('${normalizeBaseUrl(serverUrlOverride)}/api/v1/health')
        : _uri('/api/v1/health');
    final res = await _http
        .get(target, headers: const {'Accept': 'application/json'})
        .timeout(requestTimeout);
    if (res.statusCode != 200) {
      throw ApiException(
        res.statusCode,
        _extractError(res, 'Health check failed (${res.statusCode}).'),
      );
    }
    return HealthResponse.fromJson(
      jsonDecode(res.body) as Map<String, dynamic>,
    );
  }

  // ---------------------------------------------------------------------------
  // Auth
  // ---------------------------------------------------------------------------

  Future<AuthResponse> login({
    required String serverUrl,
    required String username,
    required String password,
    String? deviceName,
  }) async {
    _baseUrl = normalizeBaseUrl(serverUrl);
    final res = await _http
        .post(
          _uri('/api/v1/auth/login'),
          headers: _jsonHeaders(),
          body: jsonEncode({
            'username': username.trim(),
            'password': password,
            if (deviceName != null && deviceName.trim().isNotEmpty)
              'deviceName': deviceName.trim(),
          }),
        )
        .timeout(requestTimeout);

    if (res.statusCode != 200) {
      throw ApiException(
        res.statusCode,
        _extractError(res, 'Sign in failed (${res.statusCode}).'),
      );
    }

    final auth = AuthResponse.fromJson(
      jsonDecode(res.body) as Map<String, dynamic>,
    );
    final session = StoredSession(
      serverUrl: _baseUrl,
      accessToken: auth.accessToken,
      refreshToken: auth.refreshToken,
      deviceName: deviceName?.trim(),
      user: auth.user,
    );
    _cachedSession = session;
    await tokenStorage.saveSession(session);
    return auth;
  }

  /// Refreshes the JWT pair once even if multiple requests hit `401` together.
  Future<bool> refreshToken() {
    final existing = _refreshInFlight;
    if (existing != null) return existing;

    final future = _performRefresh();
    _refreshInFlight = future;
    future.whenComplete(() {
      if (identical(_refreshInFlight, future)) {
        _refreshInFlight = null;
      }
    });
    return future;
  }

  Future<bool> _performRefresh() async {
    final session = _cachedSession ?? await tokenStorage.readSession();
    if (session == null || session.refreshToken.isEmpty) {
      return false;
    }
    if (_baseUrl.isEmpty && session.serverUrl.isNotEmpty) {
      _baseUrl = normalizeBaseUrl(session.serverUrl);
    }

    try {
      final res = await _http
          .post(
            _uri('/api/v1/auth/refresh'),
            headers: _jsonHeaders(),
            body: jsonEncode({
              'refreshToken': session.refreshToken,
              if (session.deviceName != null && session.deviceName!.isNotEmpty)
                'deviceName': session.deviceName,
            }),
          )
          .timeout(requestTimeout);

      if (res.statusCode != 200) {
        if (res.statusCode == 401 || res.statusCode == 403) {
          _cachedSession = null;
          await tokenStorage.clearSession();
          onSessionExpired?.call();
        }
        return false;
      }

      final auth = AuthResponse.fromJson(
        jsonDecode(res.body) as Map<String, dynamic>,
      );
      final updated = session.copyWith(
        accessToken: auth.accessToken,
        refreshToken: auth.refreshToken,
        user: auth.user,
      );
      _cachedSession = updated;
      await tokenStorage.saveSession(updated);
      return true;
    } catch (_) {
      return false;
    }
  }

  Future<void> logout() async {
    final session = _cachedSession ?? await tokenStorage.readSession();
    try {
      if (session != null && _baseUrl.isNotEmpty) {
        await _http
            .post(
              _uri('/api/v1/auth/logout'),
              headers: _jsonHeaders(bearer: session.accessToken),
              body: jsonEncode({'refreshToken': session.refreshToken}),
            )
            .timeout(requestTimeout);
      }
    } catch (_) {
      // Best-effort revocation; always clear local credentials.
    } finally {
      _cachedSession = null;
      await tokenStorage.clearSession();
    }
  }

  Future<UserProfile> getMe() async {
    final res = await _authorizedRequest(
      (token) => _http.get(
        _uri('/api/v1/auth/me'),
        headers: _jsonHeaders(bearer: token),
      ),
    );
    if (res.statusCode != 200) {
      throw ApiException(
        res.statusCode,
        _extractError(res, 'Failed to load profile (${res.statusCode}).'),
      );
    }
    return UserProfile.fromJson(jsonDecode(res.body) as Map<String, dynamic>);
  }

  // ---------------------------------------------------------------------------
  // Devices
  // ---------------------------------------------------------------------------

  Future<List<DeviceDto>> getMyDevices() async {
    final res = await _authorizedRequest(
      (token) => _http.get(
        _uri('/api/v1/devices/mine'),
        headers: _jsonHeaders(bearer: token),
      ),
    );
    if (res.statusCode != 200) {
      throw ApiException(
        res.statusCode,
        _extractError(res, 'Failed to load devices (${res.statusCode}).'),
      );
    }
    final list = jsonDecode(res.body) as List<dynamic>;
    return list
        .whereType<Map<String, dynamic>>()
        .map(DeviceDto.fromJson)
        .toList();
  }

  Future<RegisteredDeviceResponse> registerDevice(
    RegisterDeviceRequest req,
  ) async {
    final res = await _authorizedRequest(
      (token) => _http.post(
        _uri('/api/v1/devices/register'),
        headers: _jsonHeaders(bearer: token),
        body: jsonEncode(req.toJson()),
      ),
    );
    if (res.statusCode != 200 && res.statusCode != 201) {
      throw ApiException(
        res.statusCode,
        _extractError(res, 'Device registration failed (${res.statusCode}).'),
      );
    }
    return RegisteredDeviceResponse.fromJson(
      jsonDecode(res.body) as Map<String, dynamic>,
    );
  }

  Future<void> sendHeartbeat(String deviceId, HeartbeatRequest req) async {
    final res = await _authorizedRequest(
      (token) => _http.post(
        _uri('/api/v1/devices/$deviceId/heartbeat'),
        headers: _jsonHeaders(bearer: token),
        body: jsonEncode(req.toJson()),
      ),
    );
    if (res.statusCode != 200) {
      throw ApiException(
        res.statusCode,
        _extractError(res, 'Heartbeat failed (${res.statusCode}).'),
      );
    }
  }

  // ---------------------------------------------------------------------------
  // Rules & Presets
  // ---------------------------------------------------------------------------

  Future<List<DnsRuleDto>> getRules() async {
    final res = await _authorizedRequest(
      (token) => _http.get(
        _uri('/api/v1/rules'),
        headers: _jsonHeaders(bearer: token),
      ),
    );
    if (res.statusCode != 200) {
      throw ApiException(
        res.statusCode,
        _extractError(res, 'Failed to load rules (${res.statusCode}).'),
      );
    }
    final list = jsonDecode(res.body) as List<dynamic>;
    return list
        .whereType<Map<String, dynamic>>()
        .map(DnsRuleDto.fromJson)
        .toList();
  }

  /// Explicitly handles:
  /// - `201 Created` -> [RuleCreated]
  /// - `202 Accepted` -> [ApprovalRequested]
  /// - `403 Forbidden` -> [RuleForbidden]
  Future<CreateRuleResult> createRule(CreateRuleRequest req) async {
    final res = await _authorizedRequest(
      (token) => _http.post(
        _uri('/api/v1/rules'),
        headers: _jsonHeaders(bearer: token),
        body: jsonEncode(req.toJson()),
      ),
    );

    if (res.statusCode == 201) {
      return RuleCreated(
        DnsRuleDto.fromJson(jsonDecode(res.body) as Map<String, dynamic>),
      );
    }
    if (res.statusCode == 202) {
      return ApprovalRequested(
        ApprovalRequestDto.fromJson(
          jsonDecode(res.body) as Map<String, dynamic>,
        ),
      );
    }
    if (res.statusCode == 403) {
      return RuleForbidden(
        _extractError(
          res,
          'Blocked by Admin policy or insufficient permissions.',
        ),
      );
    }
    throw ApiException(
      res.statusCode,
      _extractError(res, 'Failed to create rule (${res.statusCode}).'),
    );
  }

  Future<void> deleteRule(String ruleId) async {
    final res = await _authorizedRequest(
      (token) => _http.delete(
        _uri('/api/v1/rules/$ruleId'),
        headers: _jsonHeaders(bearer: token),
      ),
    );
    if (res.statusCode != 204 && res.statusCode != 200) {
      throw ApiException(
        res.statusCode,
        _extractError(res, 'Failed to delete rule (${res.statusCode}).'),
      );
    }
  }

  Future<List<ServicePresetDto>> getPresets() async {
    final res = await _authorizedRequest(
      (token) => _http.get(
        _uri('/api/v1/presets'),
        headers: _jsonHeaders(bearer: token),
      ),
    );
    if (res.statusCode != 200) {
      throw ApiException(
        res.statusCode,
        _extractError(res, 'Failed to load presets (${res.statusCode}).'),
      );
    }
    final list = jsonDecode(res.body) as List<dynamic>;
    return list
        .whereType<Map<String, dynamic>>()
        .map(ServicePresetDto.fromJson)
        .toList();
  }

  Future<TogglePresetResponse> togglePreset(
    String key,
    TogglePresetRequest req,
  ) async {
    final res = await _authorizedRequest(
      (token) => _http.post(
        _uri('/api/v1/presets/$key/toggle'),
        headers: _jsonHeaders(bearer: token),
        body: jsonEncode(req.toJson()),
      ),
    );
    if (res.statusCode != 200) {
      throw ApiException(
        res.statusCode,
        _extractError(res, 'Failed to toggle preset (${res.statusCode}).'),
      );
    }
    return TogglePresetResponse.fromJson(
      jsonDecode(res.body) as Map<String, dynamic>,
    );
  }

  // ---------------------------------------------------------------------------
  // Traffic logs
  // ---------------------------------------------------------------------------

  Future<List<TrafficLogDto>> getRecentTraffic({
    String? deviceId,
    RuleAction? action,
    int limit = 100,
  }) async {
    final clamped = limit.clamp(1, 500);
    final query = <String, String>{
      'limit': clamped.toString(),
      if (deviceId != null && deviceId.isNotEmpty) 'deviceId': deviceId,
      if (action != null) 'action': action.apiValue,
    };

    final res = await _authorizedRequest(
      (token) => _http.get(
        _uri('/api/v1/traffic/recent', query),
        headers: _jsonHeaders(bearer: token),
      ),
    );
    if (res.statusCode != 200) {
      throw ApiException(
        res.statusCode,
        _extractError(res, 'Failed to load traffic (${res.statusCode}).'),
      );
    }
    final list = jsonDecode(res.body) as List<dynamic>;
    return list
        .whereType<Map<String, dynamic>>()
        .map(TrafficLogDto.fromJson)
        .toList();
  }

  // ---------------------------------------------------------------------------
  // Authenticated request wrapper with 401 refresh retry
  // ---------------------------------------------------------------------------

  Future<http.Response> _authorizedRequest(
    Future<http.Response> Function(String accessToken) send,
  ) async {
    final session = _cachedSession ?? await tokenStorage.readSession();
    if (session == null || session.accessToken.isEmpty) {
      onSessionExpired?.call();
      throw const ApiException(401, 'Not signed in.');
    }
    _cachedSession = session;
    if (_baseUrl.isEmpty && session.serverUrl.isNotEmpty) {
      _baseUrl = normalizeBaseUrl(session.serverUrl);
    }

    final first = await send(session.accessToken).timeout(requestTimeout);
    if (first.statusCode != 401) {
      return first;
    }

    final refreshed = await refreshToken();
    if (!refreshed || _cachedSession == null) {
      throw const ApiException(401, 'Session expired. Please sign in again.');
    }

    final retried =
        await send(_cachedSession!.accessToken).timeout(requestTimeout);
    if (retried.statusCode == 401) {
      _cachedSession = null;
      await tokenStorage.clearSession();
      onSessionExpired?.call();
    }
    return retried;
  }

  void dispose() {
    _http.close();
  }
}
