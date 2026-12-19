import 'dart:async';

import 'package:flutter/foundation.dart';

import '../models/api_models.dart';
import '../services/api_client.dart';
import '../services/realtime_service.dart';

enum FeedFilter { all, blocked, allowed }

/// Application state controller (`ChangeNotifier`).
///
/// Enforces a hard [maxFeedItems] cap (200 entries) to keep RAM usage minimal
/// on older Android/iOS phones and tablets.
class AppController extends ChangeNotifier {
  AppController({
    required this.apiClient,
    required this.realtimeService,
  }) {
    _wsSub = realtimeService.events.listen(handleRealtimeEvent);
    _wsConnSub = realtimeService.connectionState.listen((connected) {
      if (_wsConnected != connected) {
        _wsConnected = connected;
        notifyListeners();
      }
    });
  }

  /// Hard memory cap for the live DNS traffic feed.
  static const int maxFeedItems = 200;

  final ApiClient apiClient;
  final RealtimeService realtimeService;

  StreamSubscription<WsEnvelope>? _wsSub;
  StreamSubscription<bool>? _wsConnSub;

  bool _isInitialized = false;
  bool _isAuthenticated = false;
  bool _isLoading = false;
  bool _isCheckingHealth = false;
  bool _wsConnected = false;

  String _serverUrl = 'http://100.64.0.10:8080';
  String? _errorMessage;
  String? _statusMessage;
  String _masterMode = 'Strict';

  UserProfile? _user;
  HealthResponse? _health;
  String? _healthError;
  int? _healthLatencyMs;
  DateTime? _healthCheckedAtUtc;

  List<DeviceDto> _devices = const [];
  List<DnsRuleDto> _rules = const [];
  List<ServicePresetDto> _presets = const [];
  List<TrafficLogDto> _feed = const [];

  String? _selectedDeviceId;
  TrafficLogDto? _selectedFeedItem;
  FeedFilter _feedFilter = FeedFilter.all;

  // ---------------------------------------------------------------------------
  // Getters
  // ---------------------------------------------------------------------------

  bool get isInitialized => _isInitialized;
  bool get isAuthenticated => _isAuthenticated;
  bool get isLoading => _isLoading;
  bool get isCheckingHealth => _isCheckingHealth;
  bool get wsConnected => _wsConnected;

  String get serverUrl => _serverUrl;
  String? get errorMessage => _errorMessage;
  String? get statusMessage => _statusMessage;
  String get masterMode => _masterMode;

  UserProfile? get user => _user;
  bool get canSelfApprove => _user?.canApproveDirectly ?? false;

  HealthResponse? get health => _health;
  String? get healthError => _healthError;
  int? get healthLatencyMs => _healthLatencyMs;
  DateTime? get healthCheckedAtUtc => _healthCheckedAtUtc;

  List<DeviceDto> get devices => _devices;
  List<DnsRuleDto> get rules => _rules;
  List<ServicePresetDto> get presets => _presets;
  List<TrafficLogDto> get feed => _feed;

  String? get selectedDeviceId => _selectedDeviceId;
  TrafficLogDto? get selectedFeedItem => _selectedFeedItem;
  FeedFilter get feedFilter => _feedFilter;

  List<TrafficLogDto> get filteredFeed {
    return _feed.where((item) {
      if (_selectedDeviceId != null &&
          _selectedDeviceId!.isNotEmpty &&
          item.deviceId != _selectedDeviceId) {
        return false;
      }
      switch (_feedFilter) {
        case FeedFilter.blocked:
          return item.isBlocked;
        case FeedFilter.allowed:
          return !item.isBlocked;
        case FeedFilter.all:
          return true;
      }
    }).toList(growable: false);
  }

  /// Resolves the device name for a device ID, or returns null.
  String? deviceNameById(String? id) {
    if (id == null || id.isEmpty) return null;
    for (final d in _devices) {
      if (d.id == id) return d.name;
    }
    return null;
  }

  /// Returns whether a preset currently has any enabled rules for the active
  /// scope/device.
  bool isPresetEnabled(String presetKey, {String? deviceId}) {
    for (final r in _rules) {
      if (r.presetKey == presetKey && r.isEnabled && !r.isExpired) {
        if (deviceId == null || r.deviceId == deviceId || r.scope == RuleScope.user) {
          return true;
        }
      }
    }
    return false;
  }

  // ---------------------------------------------------------------------------
  // Lifecycle & auth
  // ---------------------------------------------------------------------------

  Future<void> bootstrap() async {
    try {
      final session = await apiClient.loadSession();
      final savedUrl = await apiClient.tokenStorage.readServerUrl();
      if (savedUrl != null && savedUrl.isNotEmpty) {
        _serverUrl = savedUrl;
      }

      if (session != null) {
        _serverUrl = session.serverUrl;
        _user = session.user;
        _isAuthenticated = true;
        try {
          _user = await apiClient.getMe();
          await refreshAll();
          _connectRealtime();
        } on ApiException catch (e) {
          if (e.statusCode == 401) {
            _clearLocalState();
          } else {
            _errorMessage = e.message;
          }
        } catch (e) {
          _errorMessage = 'Offline mode: cannot reach server ($e).';
        }
      }
    } finally {
      _isInitialized = true;
      notifyListeners();
    }
  }

  Future<bool> login({
    required String serverUrl,
    required String username,
    required String password,
    String? deviceName,
  }) async {
    _isLoading = true;
    _errorMessage = null;
    _statusMessage = null;
    notifyListeners();

    try {
      final normalized = ApiClient.normalizeBaseUrl(serverUrl);
      final auth = await apiClient.login(
        serverUrl: normalized,
        username: username,
        password: password,
        deviceName: deviceName,
      );
      _serverUrl = normalized;
      _user = auth.user;
      _isAuthenticated = true;
      await refreshAll();
      _connectRealtime();
      return true;
    } on ApiException catch (e) {
      _errorMessage = e.message;
      return false;
    } catch (e) {
      _errorMessage = 'Cannot reach server: $e';
      return false;
    } finally {
      _isLoading = false;
      notifyListeners();
    }
  }

  Future<void> logout() async {
    realtimeService.disconnect();
    await apiClient.logout();
    _clearLocalState();
    notifyListeners();
  }

  /// Called by [ApiClient.onSessionExpired] when refresh token is invalid.
  void handleSessionExpired() {
    realtimeService.disconnect();
    _clearLocalState();
    _errorMessage = 'Session expired. Please sign in again.';
    notifyListeners();
  }

  void _clearLocalState() {
    _isAuthenticated = false;
    _wsConnected = false;
    _user = null;
    _devices = const [];
    _rules = const [];
    _presets = const [];
    _feed = const [];
    _health = null;
    _healthError = null;
    _healthLatencyMs = null;
    _healthCheckedAtUtc = null;
    _selectedDeviceId = null;
    _selectedFeedItem = null;
    _statusMessage = null;
    _errorMessage = null;
  }

  void setAppPaused(bool paused) {
    if (paused) {
      realtimeService.pause();
    } else {
      realtimeService.resume();
    }
  }

  void _connectRealtime() {
    final token = apiClient.currentSession?.accessToken;
    if (token != null && token.isNotEmpty) {
      realtimeService.connect(serverUrl: _serverUrl, accessToken: token);
    }
  }

  // ---------------------------------------------------------------------------
  // Data loading & health check
  // ---------------------------------------------------------------------------

  Future<void> refreshAll() async {
    if (!_isAuthenticated) return;
    _errorMessage = null;
    try {
      await Future.wait([
        checkHealth(),
        _loadDevices(),
        _loadRules(),
        _loadPresets(),
        _loadTraffic(),
      ]);
    } catch (e) {
      if (e is ApiException) {
        _errorMessage = e.message;
      }
    } finally {
      notifyListeners();
    }
  }

  Future<bool> checkHealth({String? serverUrlOverride}) async {
    _isCheckingHealth = true;
    _healthError = null;
    notifyListeners();

    final sw = Stopwatch()..start();
    try {
      final result = await apiClient.getHealth(
        serverUrlOverride: serverUrlOverride,
      );
      sw.stop();
      _health = result;
      _masterMode = result.masterMode;
      _healthLatencyMs = sw.elapsedMilliseconds;
      _healthCheckedAtUtc = DateTime.now().toUtc();
      return result.isHealthy;
    } on ApiException catch (e) {
      sw.stop();
      _health = null;
      _healthError = e.message;
      _healthLatencyMs = null;
      _healthCheckedAtUtc = DateTime.now().toUtc();
      return false;
    } catch (e) {
      sw.stop();
      _health = null;
      _healthError = 'Unreachable over current network/VPN ($e).';
      _healthLatencyMs = null;
      _healthCheckedAtUtc = DateTime.now().toUtc();
      return false;
    } finally {
      _isCheckingHealth = false;
      notifyListeners();
    }
  }

  Future<void> _loadDevices() async {
    _devices = await apiClient.getMyDevices();
  }

  Future<void> _loadRules() async {
    _rules = await apiClient.getRules();
  }

  Future<void> _loadPresets() async {
    _presets = await apiClient.getPresets();
  }

  Future<void> _loadTraffic() async {
    final recent = await apiClient.getRecentTraffic(limit: maxFeedItems);
    _feed = recent.length > maxFeedItems
        ? recent.sublist(0, maxFeedItems)
        : List<TrafficLogDto>.from(recent);
  }

  // ---------------------------------------------------------------------------
  // Live feed mutations & filtering
  // ---------------------------------------------------------------------------

  void setFeedFilter(FeedFilter filter) {
    if (_feedFilter == filter) return;
    _feedFilter = filter;
    notifyListeners();
  }

  void selectDeviceFilter(String? deviceId) {
    if (_selectedDeviceId == deviceId) return;
    _selectedDeviceId = deviceId;
    notifyListeners();
  }

  void selectFeedItem(TrafficLogDto? item) {
    _selectedFeedItem = item;
    notifyListeners();
  }

  void clearStatus() {
    _statusMessage = null;
    _errorMessage = null;
    notifyListeners();
  }

  /// Prepends a traffic item and enforces the [maxFeedItems] (200) cap.
  @visibleForTesting
  void prependFeedItem(TrafficLogDto item) {
    final updated = <TrafficLogDto>[item, ..._feed];
    if (updated.length > maxFeedItems) {
      _feed = updated.sublist(0, maxFeedItems);
    } else {
      _feed = updated;
    }
    notifyListeners();
  }

  /// Handles server-pushed WebSocket events.
  @visibleForTesting
  void handleRealtimeEvent(WsEnvelope event) {
    switch (event.type) {
      case 'dns.query':
        prependFeedItem(TrafficLogDto.fromWsEnvelope(event));
      case 'rule.changed':
        unawaited(_refreshRulesQuietly());
      case 'request.updated':
        final domain = event.payload['domain']?.toString() ?? 'domain';
        final status = event.payload['status']?.toString() ?? 'updated';
        _statusMessage = 'Approval request for $domain: $status';
        notifyListeners();
      case 'device.updated':
        final id = event.payload['deviceId']?.toString() ?? event.deviceId;
        final mode = event.payload['overrideMode']?.toString();
        final online = event.payload['online'];
        if (id != null && _devices.any((d) => d.id == id)) {
          _devices = _devices.map((d) {
            if (d.id != id) return d;
            return d.copyWith(
              overrideMode: mode ?? d.overrideMode,
              onlineOverride: online is bool ? online : d.onlineOverride,
              lastSeenUtc: event.timestampUtc,
            );
          }).toList(growable: false);
          notifyListeners();
        } else {
          unawaited(_refreshDevicesQuietly());
        }
      case 'mode.changed':
        final next = event.payload['masterMode']?.toString();
        if (next != null && next.isNotEmpty) {
          _masterMode = next;
          notifyListeners();
        }
    }
  }

  Future<void> _refreshRulesQuietly() async {
    try {
      await _loadRules();
      notifyListeners();
    } catch (_) {}
  }

  Future<void> _refreshDevicesQuietly() async {
    try {
      await _loadDevices();
      notifyListeners();
    } catch (_) {}
  }

  // ---------------------------------------------------------------------------
  // Rules & presets
  // ---------------------------------------------------------------------------

  Future<CreateRuleResult?> createRule(CreateRuleRequest req) async {
    _errorMessage = null;
    try {
      final result = await apiClient.createRule(req);
      switch (result) {
        case RuleCreated(:final rule):
          _rules = [rule, ..._rules.where((r) => r.id != rule.id)];
          _statusMessage =
              '${rule.action.apiValue} rule added for ${rule.pattern}';
        case ApprovalRequested(:final request):
          _statusMessage =
              'Approval requested for ${request.domain} (${request.status})';
        case RuleForbidden(:final message):
          _errorMessage = message;
      }
      notifyListeners();
      return result;
    } on ApiException catch (e) {
      _errorMessage = e.message;
      notifyListeners();
      return null;
    }
  }

  Future<CreateRuleResult?> allowDomain({
    required String domain,
    String? deviceId,
    int? durationMinutes,
  }) {
    final useDevice = deviceId != null && deviceId.isNotEmpty;
    return createRule(
      CreateRuleRequest(
        pattern: domain,
        matchType: DomainMatchType.wildcard,
        action: RuleAction.allow,
        scope: useDevice ? RuleScope.device : RuleScope.user,
        deviceId: useDevice ? deviceId : null,
        durationMinutes: durationMinutes,
        note: durationMinutes != null
            ? 'Mobile quick-allow (${durationMinutes}m)'
            : 'Mobile quick-allow (forever)',
      ),
    );
  }

  Future<CreateRuleResult?> denyDomain({
    required String domain,
    String? deviceId,
  }) {
    final useDevice = deviceId != null && deviceId.isNotEmpty;
    return createRule(
      CreateRuleRequest(
        pattern: domain,
        matchType: DomainMatchType.wildcard,
        action: RuleAction.deny,
        scope: useDevice ? RuleScope.device : RuleScope.user,
        deviceId: useDevice ? deviceId : null,
        note: 'Mobile quick-deny',
      ),
    );
  }

  Future<bool> deleteRule(String ruleId) async {
    _errorMessage = null;
    try {
      await apiClient.deleteRule(ruleId);
      _rules = _rules.where((r) => r.id != ruleId).toList(growable: false);
      _statusMessage = 'Rule deleted.';
      notifyListeners();
      return true;
    } on ApiException catch (e) {
      _errorMessage = e.message;
      notifyListeners();
      return false;
    }
  }

  Future<bool> togglePreset({
    required String key,
    required bool enabled,
    String? deviceId,
    int? durationMinutes,
  }) async {
    _errorMessage = null;
    try {
      final useDevice = deviceId != null && deviceId.isNotEmpty;
      final res = await apiClient.togglePreset(
        key,
        TogglePresetRequest(
          enabled: enabled,
          scope: useDevice ? RuleScope.device : RuleScope.user,
          deviceId: useDevice ? deviceId : null,
          durationMinutes: durationMinutes,
        ),
      );
      await _loadRules();
      _statusMessage = res.enabled
          ? 'Enabled preset ${res.preset} (${res.count} domains)'
          : 'Disabled preset ${res.preset}';
      notifyListeners();
      return true;
    } on ApiException catch (e) {
      _errorMessage = e.message;
      notifyListeners();
      return false;
    }
  }

  @override
  void dispose() {
    _wsSub?.cancel();
    _wsConnSub?.cancel();
    super.dispose();
  }
}
