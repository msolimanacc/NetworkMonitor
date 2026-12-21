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
/// - Strict URL validation (defaults scheme-less inputs to `https://`).
/// - Automatic single-flight JWT refresh and retry on HTTP `401`.
/// - Session epoch guard preventing logout/login races.
/// - Safe JSON decoding and explicit `CreateRuleResult` mapping.
class ApiClient {
  ApiClient({
    required this.tokenStorage,
    http.Client? httpClient,
    String? initialBaseUrl,
    this.requestTimeout = const Duration(seconds: 12),
    this.onSessionExpired,
    this.onTokenRefreshed,
  })  : _http = httpClient ?? http.Client(),
        _baseUrl = _tryNormalizeSilently(initialBaseUrl ?? '');

  final TokenStorage tokenStorage;
  final http.Client _http;
  final Duration requestTimeout;
  final void Function()? onSessionExpired;
  final void Function(String accessToken)? onTokenRefreshed;

  String _baseUrl;
  StoredSession? _cachedSession;
  Future<bool>? _refreshInFlight;
  int _sessionEpoch = 0;
  int? _expiredNotifiedEpoch;

  String get baseUrl => _baseUrl;
  StoredSession? get currentSession => _cachedSession;

  set baseUrl(String value) {
    _baseUrl = normalizeBaseUrl(value);
  }

  static String _tryNormalizeSilently(String raw) {
    if (raw.trim().isEmpty) return '';
    try {
      return normalizeBaseUrl(raw);
    } on ApiException {
      return '';
    }
  }

  /// Validates and normalizes a server base URL.
  /// Defaults scheme-less URLs to `https://`, rejects non-HTTP(S) schemes,
  /// embedded credentials, query parameters, and fragments.
  static String normalizeBaseUrl(String raw) {
    var trimmed = raw.trim();
    if (trimmed.isEmpty) return '';

    while (trimmed.endsWith('/')) {
      trimmed = trimmed.substring(0, trimmed.length - 1);
    }
    if (!trimmed.contains('://')) {
      trimmed = 'https://$trimmed';
    }

    final Uri parsed;
    try {
      parsed = Uri.parse(trimmed);
    } on FormatException {
      throw const ApiException(0, 'Invalid server URL format.');
    }

    if (parsed.scheme != 'http' && parsed.scheme != 'https') {
      throw const ApiException(0, 'Server URL must use https:// or http://.');
    }
    if (parsed.host.isEmpty) {
      throw const ApiException(0, 'Server URL must include a hostname or IP.');
    }
    if (parsed.userInfo.isNotEmpty) {
      throw const ApiException(0, 'Server URL must not contain credentials.');
    }
    if (parsed.hasQuery || parsed.hasFragment) {
      throw const ApiException(
        0,
        'Server URL must not contain query parameters or fragments.',
      );
    }

    return parsed.toString().replaceAll(RegExp(r'/+$'), '');
  }

  void _notifySessionExpiredOnce(int epoch) {
    if (_expiredNotifiedEpoch == epoch) return;
    _expiredNotifiedEpoch = epoch;
    onSessionExpired?.call();
  }

  Map<String, dynamic> _decodeJsonObject(http.Response res) {
    try {
      final decoded = jsonDecode(res.body);
      if (decoded is Map<String, dynamic>) return decoded;
    } catch (_) {
      // Fall through to ApiException.
    }
    throw ApiException(res.statusCode, 'Unexpected server response format.');
  }

  List<dynamic> _decodeJsonList(http.Response res) {
    try {
      final decoded = jsonDecode(res.body);
      if (decoded is List<dynamic>) return decoded;
    } catch (_) {
      // Fall through to ApiException.
    }
    throw ApiException(res.statusCode, 'Unexpected server response format.');
  }

  Future<StoredSession?> loadSession() async {
    _cachedSession = await tokenStorage.readSession();
    if (_cachedSession != null) {
      _baseUrl = _tryNormalizeSilently(_cachedSession!.serverUrl);
    } else {
      final savedUrl = await tokenStorage.readServerUrl();
      if (savedUrl != null && savedUrl.isNotEmpty) {
        _baseUrl = _tryNormalizeSilently(savedUrl);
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
    Uri target;
    if (serverUrlOverride != null) {
      final normalized = normalizeBaseUrl(serverUrlOverride);
      if (normalized.isEmpty) {
        throw const ApiException(0, 'Server URL is required.');
      }
      target = Uri.parse('$normalized/api/v1/health');
    } else {
      target = _uri('/api/v1/health');
    }
    final res = await _http
        .get(target, headers: const {'Accept': 'application/json'})
        .timeout(requestTimeout);
    if (res.statusCode != 200) {
      throw ApiException(
        res.statusCode,
        _extractError(res, 'Health check failed (${res.statusCode}).'),
      );
    }
    return HealthResponse.fromJson(_decodeJsonObject(res));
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
    final targetBase = normalizeBaseUrl(serverUrl);
    if (targetBase.isEmpty) {
      throw const ApiException(0, 'Server URL is required.');
    }
    final loginEpoch = ++_sessionEpoch;
    _refreshInFlight = null;
    _expiredNotifiedEpoch = null;

    final res = await _http
        .post(
          Uri.parse('$targetBase/api/v1/auth/login'),
          headers: _jsonHeaders(),
          body: jsonEncode({
            'username': username.trim(),
            'password': password,
            if (deviceName != null && deviceName.trim().isNotEmpty)
              'deviceName': deviceName.trim(),
          }),
        )
        .timeout(requestTimeout);

    if (loginEpoch != _sessionEpoch) {
      throw const ApiException(0, 'Sign-in cancelled.');
    }

    if (res.statusCode != 200) {
      throw ApiException(
        res.statusCode,
        _extractError(res, 'Sign in failed (${res.statusCode}).'),
      );
    }

    final auth = AuthResponse.fromJson(_decodeJsonObject(res));
    if (auth.accessToken.isEmpty || auth.refreshToken.isEmpty) {
      throw const ApiException(500, 'Server returned empty auth tokens.');
    }
    if (loginEpoch != _sessionEpoch) {
      throw const ApiException(0, 'Sign-in cancelled.');
    }

    final session = StoredSession(
      serverUrl: targetBase,
      accessToken: auth.accessToken,
      refreshToken: auth.refreshToken,
      deviceName: deviceName?.trim(),
      user: auth.user,
    );
    _baseUrl = targetBase;
    _cachedSession = session;
    await tokenStorage.saveSession(session);
    if (loginEpoch != _sessionEpoch) {
      // Only wipe storage if no newer login replaced _cachedSession.
      if (_cachedSession == null) {
        await tokenStorage.clearSession();
      }
      throw const ApiException(0, 'Sign-in cancelled.');
    }
    return auth;
  }

  /// Refreshes the JWT pair once even if multiple requests hit `401` together.
  Future<bool> refreshToken() {
    final existing = _refreshInFlight;
    if (existing != null) return existing;

    final epoch = _sessionEpoch;
    final future = _performRefresh(epoch);
    _refreshInFlight = future;
    unawaited(
      future.whenComplete(() {
        if (identical(_refreshInFlight, future)) {
          _refreshInFlight = null;
        }
      }),
    );
    return future;
  }

  Future<bool> _performRefresh(int epoch) async {
    final session = _cachedSession ?? await tokenStorage.readSession();
    if (epoch != _sessionEpoch) return false;
    if (session == null || session.refreshToken.isEmpty) {
      return false;
    }
    final targetBase = _baseUrl.isNotEmpty
        ? _baseUrl
        : _tryNormalizeSilently(session.serverUrl);
    if (targetBase.isEmpty) return false;

    try {
      final res = await _http
          .post(
            Uri.parse('$targetBase/api/v1/auth/refresh'),
            headers: _jsonHeaders(),
            body: jsonEncode({
              'refreshToken': session.refreshToken,
              if (session.deviceName != null && session.deviceName!.isNotEmpty)
                'deviceName': session.deviceName,
            }),
          )
          .timeout(requestTimeout);

      // Bail out if user logged out or switched accounts while refresh was in flight
      if (epoch != _sessionEpoch) return false;

      if (res.statusCode != 200) {
        if (res.statusCode == 401 || res.statusCode == 403) {
          _cachedSession = null;
          await tokenStorage.clearSession();
          if (epoch != _sessionEpoch) return false;
          _notifySessionExpiredOnce(epoch);
        }
        return false;
      }

      final auth = AuthResponse.fromJson(_decodeJsonObject(res));
      if (auth.accessToken.isEmpty || auth.refreshToken.isEmpty) {
        return false;
      }
      if (epoch != _sessionEpoch) return false;

      final updated = session.copyWith(
        accessToken: auth.accessToken,
        refreshToken: auth.refreshToken,
        user: auth.user.id.isNotEmpty ? auth.user : session.user,
      );
      _cachedSession = updated;
      await tokenStorage.saveSession(updated);
      if (epoch != _sessionEpoch) {
        if (_cachedSession == null) {
          await tokenStorage.clearSession();
        }
        return false;
      }
      onTokenRefreshed?.call(auth.accessToken);
      return true;
    } catch (_) {
      return false;
    }
  }

  Future<void> logout() async {
    _sessionEpoch++;
    _refreshInFlight = null;
    _expiredNotifiedEpoch = null;
    final cached = _cachedSession;
    _cachedSession = null;
    final base = _baseUrl;
    final session = cached ?? await tokenStorage.readSession();
    await tokenStorage.clearSession();

    try {
      if (session != null && base.isNotEmpty) {
        await _http
            .post(
              Uri.parse('$base/api/v1/auth/logout'),
              headers: _jsonHeaders(bearer: session.accessToken),
              body: jsonEncode({'refreshToken': session.refreshToken}),
            )
            .timeout(requestTimeout);
      }
    } catch (_) {
      // Best-effort server revocation; local session is already cleared.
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
    return UserProfile.fromJson(_decodeJsonObject(res));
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
    return _decodeJsonList(res)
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
    return RegisteredDeviceResponse.fromJson(_decodeJsonObject(res));
  }

  Future<void> sendHeartbeat(String deviceId, HeartbeatRequest req) async {
    final encodedId = Uri.encodeComponent(deviceId);
    final res = await _authorizedRequest(
      (token) => _http.post(
        _uri('/api/v1/devices/$encodedId/heartbeat'),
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
    return _decodeJsonList(res)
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
      return RuleCreated(DnsRuleDto.fromJson(_decodeJsonObject(res)));
    }
    if (res.statusCode == 202) {
      return ApprovalRequested(
        ApprovalRequestDto.fromJson(_decodeJsonObject(res)),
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
    final encodedId = Uri.encodeComponent(ruleId);
    final res = await _authorizedRequest(
      (token) => _http.delete(
        _uri('/api/v1/rules/$encodedId'),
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
    return _decodeJsonList(res)
        .whereType<Map<String, dynamic>>()
        .map(ServicePresetDto.fromJson)
        .toList();
  }

  Future<TogglePresetResponse> togglePreset(
    String key,
    TogglePresetRequest req,
  ) async {
    final encodedKey = Uri.encodeComponent(key);
    final res = await _authorizedRequest(
      (token) => _http.post(
        _uri('/api/v1/presets/$encodedKey/toggle'),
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
    return TogglePresetResponse.fromJson(_decodeJsonObject(res));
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
    return _decodeJsonList(res)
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
    final epoch = _sessionEpoch;
    final session = _cachedSession ?? await tokenStorage.readSession();
    if (epoch != _sessionEpoch) {
      throw const ApiException(401, 'Session changed.');
    }
    if (session == null || session.accessToken.isEmpty) {
      _notifySessionExpiredOnce(epoch);
      throw const ApiException(401, 'Not signed in.');
    }
    _cachedSession = session;
    if (_baseUrl.isEmpty && session.serverUrl.isNotEmpty) {
      _baseUrl = _tryNormalizeSilently(session.serverUrl);
    }

    final first = await send(session.accessToken).timeout(requestTimeout);
    if (first.statusCode != 401) {
      return first;
    }

    final refreshed = await refreshToken();
    if (epoch != _sessionEpoch) {
      throw const ApiException(401, 'Session changed.');
    }
    if (!refreshed || _cachedSession == null) {
      throw const ApiException(401, 'Session expired. Please sign in again.');
    }

    final retried =
        await send(_cachedSession!.accessToken).timeout(requestTimeout);
    if (retried.statusCode == 401 && epoch == _sessionEpoch) {
      _cachedSession = null;
      await tokenStorage.clearSession();
      if (epoch == _sessionEpoch) {
        _notifySessionExpiredOnce(epoch);
      }
    }
    return retried;
  }

  void dispose() {
    _http.close();
  }
}
