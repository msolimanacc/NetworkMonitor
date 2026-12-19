import 'dart:async';

import 'package:flutter/foundation.dart';

import '../models/api_models.dart';
import '../services/api_client.dart';
import '../services/realtime_service.dart';

enum FeedFilter { all, blocked, allowed }

/// Application state controller (`ChangeNotifier`).
///
/// Enforces a hard [maxFeedItems] cap (200 entries), tracks session epochs to
/// prevent stale async overwrites on logout/account switch, and coalesces rapid
/// WebSocket `dns.query` bursts to keep older mobile devices responsive.
class AppController extends ChangeNotifier {
  AppController({
    required this.apiClient,
    required this.realtimeService,
  }) {
    _wsSub = realtimeService.events.listen(handleRealtimeEvent);
    _wsConnSub = realtimeService.connectionState.listen((connected) {
      if (_wsConnected != connected) {
        _wsConnected = connected;
        _notifySafe();
      }
    });
  }

  /// Hard memory cap for the live DNS traffic feed.
  static const int maxFeedItems = 200;

  final ApiClient apiClient;
  final RealtimeService realtimeService;

  StreamSubscription<WsEnvelope>? _wsSub;
  StreamSubscription<bool>? _wsConnSub;
  Timer? _feedNotifyTimer;
  final List<TrafficLogDto> _pendingFeedItems = [];

  bool _disposed = false;
  int _sessionEpoch = 0;

  bool _isInitialized = false;
  bool _isAuthenticated = false;
  bool _isLoading = false;
  bool _isCheckingHealth = false;
  bool _wsConnected = false;

  String _serverUrl = '';
  String? _errorMessage;
  String? _statusMessage;
  String _masterMode = 'Unknown';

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

  void _notifySafe() {
    if (!_disposed) {
      notifyListeners();
    }
  }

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
        if (deviceId == null) return true;
        if (r.scope == RuleScope.device && r.deviceId == deviceId) return true;
      }
    }
    return false;
  }

  // ---------------------------------------------------------------------------
  // Lifecycle & auth
  // ---------------------------------------------------------------------------

  Future<void> bootstrap() async {
    final epoch = ++_sessionEpoch;
    try {
      final session = await apiClient.loadSession();
      if (epoch != _sessionEpoch) return;

      final savedUrl = await apiClient.tokenStorage.readServerUrl();
      if (epoch != _sessionEpoch) return;

      if (savedUrl != null && savedUrl.isNotEmpty) {
        _serverUrl = savedUrl;
      }

      if (session != null) {
        _serverUrl = session.serverUrl;
        _user = session.user;
        _isAuthenticated = true;
        try {
          final me = await apiClient.getMe();
          if (epoch != _sessionEpoch) return;
          _user = me;
          final current = apiClient.currentSession;
          if (current != null) {
            await apiClient.tokenStorage.saveSession(current.copyWith(user: me));
          }
          await refreshAll();
          if (epoch == _sessionEpoch && _isAuthenticated) {
            _connectRealtime();
          }
        } on ApiException catch (e) {
          if (epoch != _sessionEpoch) return;
          if (e.statusCode == 401) {
            final previousError = _errorMessage;
            _clearLocalState();
            _errorMessage = previousError ?? 'Session expired. Please sign in again.';
          } else {
            _errorMessage = e.message;
          }
        } catch (e) {
          if (epoch != _sessionEpoch) return;
          _errorMessage = 'Offline mode: cannot reach server ($e).';
        }
      }
    } catch (e) {
      if (epoch == _sessionEpoch) {
        _errorMessage = 'Failed to restore saved session ($e).';
      }
    } finally {
      _isInitialized = true;
      _notifySafe();
    }
  }

  Future<bool> login({
    required String serverUrl,
    required String username,
    required String password,
    String? deviceName,
  }) async {
    final epoch = ++_sessionEpoch;
    _isLoading = true;
    _errorMessage = null;
    _statusMessage = null;
    _notifySafe();

    try {
      final normalized = ApiClient.normalizeBaseUrl(serverUrl);
      final auth = await apiClient.login(
        serverUrl: normalized,
        username: username,
        password: password,
        deviceName: deviceName,
      );
      if (epoch != _sessionEpoch) return false;
      _serverUrl = normalized;
      _user = auth.user;
      _isAuthenticated = true;
      _connectRealtime();
      await refreshAll();
      return epoch == _sessionEpoch;
    } on ApiException catch (e) {
      if (epoch == _sessionEpoch) _errorMessage = e.message;
      return false;
    } catch (e) {
      if (epoch == _sessionEpoch) _errorMessage = 'Cannot reach server: $e';
      return false;
    } finally {
      if (epoch == _sessionEpoch) {
        _isLoading = false;
        _notifySafe();
      }
    }
  }

  Future<void> logout() async {
    _sessionEpoch++;
    realtimeService.disconnect();
    _clearLocalState();
    _notifySafe();
    await apiClient.logout();
  }

  /// Called by [ApiClient.onSessionExpired] when refresh token is invalid.
  void handleSessionExpired() {
    _sessionEpoch++;
    realtimeService.disconnect();
    _clearLocalState();
    _errorMessage = 'Session expired. Please sign in again.';
    _notifySafe();
  }

  void _clearLocalState() {
    _feedNotifyTimer?.cancel();
    _feedNotifyTimer = null;
    _pendingFeedItems.clear();
    _isLoading = false;
    _isAuthenticated = false;
    _wsConnected = false;
    _user = null;
    _devices = const [];
    _rules = const [];
    _presets = const [];
    _feed = const [];
    _health = null;
    _masterMode = 'Unknown';
    _healthError = null;
    _healthLatencyMs = null;
    _healthCheckedAtUtc = null;
    _selectedDeviceId = null;
    _selectedFeedItem = null;
    _feedFilter = FeedFilter.all;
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
    final epoch = _sessionEpoch;
    _errorMessage = null;
    try {
      await Future.wait([
        checkHealth(),
        _loadDevices(epoch),
        _loadRules(epoch),
        _loadPresets(epoch),
        _loadTraffic(epoch),
      ]);
    } on ApiException catch (e) {
      if (epoch == _sessionEpoch) _errorMessage = e.message;
    } catch (e) {
      if (epoch == _sessionEpoch) _errorMessage = 'Refresh failed: $e';
    } finally {
      _notifySafe();
    }
  }

  /// Checks server health. Pass [mutateGlobalState]: `false` for pre-login test pings.
  Future<bool> checkHealth({
    String? serverUrlOverride,
    bool mutateGlobalState = true,
  }) async {
    final epoch = _sessionEpoch;
    if (mutateGlobalState) {
      _isCheckingHealth = true;
      _healthError = null;
      _notifySafe();
    }

    final sw = Stopwatch()..start();
    try {
      final result = await apiClient.getHealth(
        serverUrlOverride: serverUrlOverride,
      );
      sw.stop();
      if (_disposed || (mutateGlobalState && epoch != _sessionEpoch)) {
        return result.isHealthy;
      }
      if (mutateGlobalState) {
        _health = result;
        _masterMode = result.masterMode;
        _healthLatencyMs = sw.elapsedMilliseconds;
        _healthCheckedAtUtc = DateTime.now().toUtc();
      }
      return result.isHealthy;
    } on ApiException catch (e) {
      sw.stop();
      if (!_disposed && mutateGlobalState && epoch == _sessionEpoch) {
        _health = null;
        _healthError = e.message;
        _healthLatencyMs = null;
        _healthCheckedAtUtc = DateTime.now().toUtc();
      }
      return false;
    } catch (e) {
      sw.stop();
      final msg = 'Unreachable over current network/VPN ($e).';
      if (!_disposed && mutateGlobalState && epoch == _sessionEpoch) {
        _health = null;
        _healthError = msg;
        _healthLatencyMs = null;
        _healthCheckedAtUtc = DateTime.now().toUtc();
      }
      return false;
    } finally {
      if (mutateGlobalState && !_disposed && epoch == _sessionEpoch) {
        _isCheckingHealth = false;
        _notifySafe();
      }
    }
  }

  Future<void> _loadDevices(int epoch) async {
    final next = await apiClient.getMyDevices();
    if (epoch != _sessionEpoch) return;
    _devices = next;
  }

  Future<void> _loadRules(int epoch) async {
    final next = await apiClient.getRules();
    if (epoch != _sessionEpoch) return;
    _rules = next;
  }

  Future<void> _loadPresets(int epoch) async {
    final next = await apiClient.getPresets();
    if (epoch != _sessionEpoch) return;
    _presets = next;
  }

  Future<void> _loadTraffic(int epoch) async {
    final recent = await apiClient.getRecentTraffic(limit: maxFeedItems);
    if (epoch != _sessionEpoch) return;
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
    if (_selectedFeedItem != null && !filteredFeed.contains(_selectedFeedItem)) {
      _selectedFeedItem = null;
    }
    _notifySafe();
  }

  void selectDeviceFilter(String? deviceId) {
    if (_selectedDeviceId == deviceId) return;
    _selectedDeviceId = deviceId;
    if (_selectedFeedItem != null && !filteredFeed.contains(_selectedFeedItem)) {
      _selectedFeedItem = null;
    }
    _notifySafe();
  }

  void selectFeedItem(TrafficLogDto? item) {
    _selectedFeedItem = item;
    _notifySafe();
  }

  void clearStatus() {
    _statusMessage = null;
    _errorMessage = null;
    _notifySafe();
  }

  /// Prepends a traffic item immediately and enforces the [maxFeedItems] (200) cap.
  @visibleForTesting
  void prependFeedItem(TrafficLogDto item) {
    final updated = <TrafficLogDto>[item, ..._feed];
    _feed = updated.length > maxFeedItems
        ? updated.sublist(0, maxFeedItems)
        : updated;
    _notifySafe();
  }

  void _enqueueFeedItem(TrafficLogDto item) {
    _pendingFeedItems.insert(0, item);
    if (_pendingFeedItems.length > maxFeedItems) {
      _pendingFeedItems.removeRange(maxFeedItems, _pendingFeedItems.length);
    }
    _feedNotifyTimer ??= Timer(const Duration(milliseconds: 150), () {
      _feedNotifyTimer = null;
      if (_pendingFeedItems.isEmpty || _disposed) return;
      final merged = <TrafficLogDto>[..._pendingFeedItems, ..._feed];
      _pendingFeedItems.clear();
      _feed = merged.length > maxFeedItems
          ? merged.sublist(0, maxFeedItems)
          : merged;
      _notifySafe();
    });
  }

  /// Handles server-pushed WebSocket events.
  @visibleForTesting
  void handleRealtimeEvent(WsEnvelope event) {
    final epoch = _sessionEpoch;
    switch (event.type) {
      case 'dns.query':
        _enqueueFeedItem(TrafficLogDto.fromWsEnvelope(event));
      case 'rule.changed':
        unawaited(_refreshRulesQuietly(epoch));
      case 'request.updated':
        final domain = event.payload['domain']?.toString() ?? 'domain';
        final status = event.payload['status']?.toString() ?? 'updated';
        _statusMessage = 'Approval request for $domain: $status';
        _notifySafe();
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
          _notifySafe();
        } else {
          unawaited(_refreshDevicesQuietly(epoch));
        }
      case 'mode.changed':
        final next = event.payload['masterMode']?.toString();
        if (next != null && next.isNotEmpty) {
          _masterMode = next;
          _notifySafe();
        }
    }
  }

  Future<void> _refreshRulesQuietly(int epoch) async {
    try {
      await _loadRules(epoch);
      if (epoch == _sessionEpoch) _notifySafe();
    } catch (_) {}
  }

  Future<void> _refreshDevicesQuietly(int epoch) async {
    try {
      await _loadDevices(epoch);
      if (epoch == _sessionEpoch) _notifySafe();
    } catch (_) {}
  }

  // ---------------------------------------------------------------------------
  // Rules & presets
  // ---------------------------------------------------------------------------

  Future<CreateRuleResult?> createRule(CreateRuleRequest req) async {
    final epoch = _sessionEpoch;
    _errorMessage = null;
    try {
      final result = await apiClient.createRule(req);
      if (epoch != _sessionEpoch) return null;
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
      _notifySafe();
      return result;
    } on ApiException catch (e) {
      if (epoch == _sessionEpoch) {
        _errorMessage = e.message;
        _notifySafe();
      }
      return null;
    } catch (e) {
      if (epoch == _sessionEpoch) {
        _errorMessage = 'Failed to save rule: $e';
        _notifySafe();
      }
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
    final epoch = _sessionEpoch;
    _errorMessage = null;
    try {
      await apiClient.deleteRule(ruleId);
      if (epoch != _sessionEpoch) return false;
      _rules = _rules.where((r) => r.id != ruleId).toList(growable: false);
      _statusMessage = 'Rule deleted.';
      _notifySafe();
      return true;
    } on ApiException catch (e) {
      if (epoch == _sessionEpoch) {
        _errorMessage = e.message;
        _notifySafe();
      }
      return false;
    } catch (e) {
      if (epoch == _sessionEpoch) {
        _errorMessage = 'Failed to delete rule: $e';
        _notifySafe();
      }
      return false;
    }
  }

  Future<bool> togglePreset({
    required String key,
    required bool enabled,
    String? deviceId,
    int? durationMinutes,
  }) async {
    final epoch = _sessionEpoch;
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
      if (epoch != _sessionEpoch) return false;
      await _loadRules(epoch);
      if (epoch != _sessionEpoch) return false;
      _statusMessage = res.enabled
          ? 'Enabled preset ${res.preset} (${res.count} domains)'
          : 'Disabled preset ${res.preset}';
      _notifySafe();
      return true;
    } on ApiException catch (e) {
      if (epoch == _sessionEpoch) {
        _errorMessage = e.message;
        _notifySafe();
      }
      return false;
    } catch (e) {
      if (epoch == _sessionEpoch) {
        _errorMessage = 'Failed to toggle preset: $e';
        _notifySafe();
      }
      return false;
    }
  }

  @override
  void dispose() {
    _disposed = true;
    _feedNotifyTimer?.cancel();
    unawaited(_wsSub?.cancel());
    unawaited(_wsConnSub?.cancel());
    super.dispose();
  }
}
