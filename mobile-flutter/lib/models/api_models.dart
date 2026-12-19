/// Typed data models matching `/data/Dev/AI/NetworkMonitor/docs/api-contract.md`.
///
/// All JSON keys use `camelCase`. Enum values are parsed defensively from both
/// strings (contract) and integer ordinals (fallback).
library;

enum DomainMatchType {
  wildcard('Wildcard'),
  exact('Exact');

  const DomainMatchType(this.apiValue);
  final String apiValue;

  static DomainMatchType parse(Object? raw) {
    final s = raw?.toString().toLowerCase() ?? '';
    if (s == 'exact' || s == '1') return DomainMatchType.exact;
    return DomainMatchType.wildcard;
  }
}

enum RuleAction {
  allow('Allow'),
  deny('Deny');

  const RuleAction(this.apiValue);
  final String apiValue;

  static RuleAction parse(Object? raw) {
    final s = raw?.toString().toLowerCase() ?? '';
    if (s == 'allow' || s == '0') return RuleAction.allow;
    // Fail safe: unrecognized actions render as Deny
    return RuleAction.deny;
  }
}

enum RuleScope {
  globalHardBlock('GlobalHardBlock'),
  globalHardAllow('GlobalHardAllow'),
  user('User'),
  device('Device');

  const RuleScope(this.apiValue);
  final String apiValue;

  bool get isGlobal =>
      this == RuleScope.globalHardBlock || this == RuleScope.globalHardAllow;

  static RuleScope parse(Object? raw) {
    switch (raw?.toString().toLowerCase()) {
      case 'globalhardblock':
      case '0':
        return RuleScope.globalHardBlock;
      case 'globalhardallow':
      case '1':
        return RuleScope.globalHardAllow;
      case 'user':
      case '2':
        return RuleScope.user;
      case 'device':
      case '3':
      default:
        return RuleScope.device;
    }
  }
}

enum OsType {
  unknown('Unknown'),
  windows('Windows'),
  macOS('MacOS'),
  linux('Linux'),
  android('Android'),
  iOS('iOS'),
  ioT('IoT');

  const OsType(this.apiValue);
  final String apiValue;

  static OsType parse(Object? raw) {
    switch (raw?.toString().toLowerCase()) {
      case 'windows':
      case '1':
        return OsType.windows;
      case 'macos':
      case '2':
        return OsType.macOS;
      case 'linux':
      case '3':
        return OsType.linux;
      case 'android':
      case '4':
        return OsType.android;
      case 'ios':
      case '5':
        return OsType.iOS;
      case 'iot':
      case '6':
        return OsType.ioT;
      default:
        return OsType.unknown;
    }
  }
}

enum ClientKind {
  lanOnly('LanOnly'),
  desktopAgent('DesktopAgent'),
  mobileApp('MobileApp'),
  serverCli('ServerCli');

  const ClientKind(this.apiValue);
  final String apiValue;

  static ClientKind parse(Object? raw) {
    switch (raw?.toString().toLowerCase()) {
      case 'desktopagent':
      case '1':
        return ClientKind.desktopAgent;
      case 'mobileapp':
      case '2':
        return ClientKind.mobileApp;
      case 'servercli':
      case '3':
        return ClientKind.serverCli;
      default:
        return ClientKind.lanOnly;
    }
  }
}

DateTime? _parseDate(Object? raw) {
  if (raw == null) return null;
  if (raw is DateTime) return raw.toUtc();
  return DateTime.tryParse(raw.toString())?.toUtc();
}

int _parseInt(Object? raw, [int fallback = 0]) {
  if (raw is int) return raw;
  if (raw is num) return raw.toInt();
  return int.tryParse(raw?.toString() ?? '') ?? fallback;
}

double _parseDouble(Object? raw, [double fallback = 0]) {
  if (raw is double) return raw;
  if (raw is num) return raw.toDouble();
  return double.tryParse(raw?.toString() ?? '') ?? fallback;
}

bool _parseBool(Object? raw, [bool fallback = false]) {
  if (raw is bool) return raw;
  final s = raw?.toString().toLowerCase();
  if (s == 'true' || s == '1') return true;
  if (s == 'false' || s == '0') return false;
  return fallback;
}

/// `GET /api/v1/health`
class HealthResponse {
  const HealthResponse({
    required this.status,
    required this.masterMode,
    required this.dnsEnabled,
    required this.dnsPort,
    required this.serverTimeUtc,
  });

  final String status;
  final String masterMode;
  final bool dnsEnabled;
  final int dnsPort;
  final DateTime? serverTimeUtc;

  bool get isHealthy => status.toLowerCase() == 'ok';

  factory HealthResponse.fromJson(Map<String, dynamic> json) {
    return HealthResponse(
      status: json['status']?.toString() ?? 'unknown',
      masterMode: json['masterMode']?.toString() ?? 'Strict',
      dnsEnabled: _parseBool(json['dnsEnabled']),
      dnsPort: _parseInt(json['dnsPort'], 53),
      serverTimeUtc: _parseDate(json['serverTimeUtc']),
    );
  }
}

/// User object returned by `/api/v1/auth/login`, `/refresh`, and `/me`.
class UserProfile {
  const UserProfile({
    required this.id,
    required this.username,
    required this.role,
    required this.canSelfApprove,
    this.isActive = true,
  });

  final String id;
  final String username;
  final String role;
  final bool canSelfApprove;
  final bool isActive;

  bool get isAdmin => role.toLowerCase() == 'admin';

  /// Effective permission to create `Allow` rules directly without admin approval.
  bool get canApproveDirectly => isAdmin || canSelfApprove;

  factory UserProfile.fromJson(Map<String, dynamic> json) {
    return UserProfile(
      id: json['id']?.toString() ?? '',
      username: json['username']?.toString() ?? '',
      role: json['role']?.toString() ?? 'User',
      canSelfApprove: _parseBool(json['canSelfApprove']),
      isActive: _parseBool(json['isActive'], true),
    );
  }

  Map<String, dynamic> toJson() => {
        'id': id,
        'username': username,
        'role': role,
        'canSelfApprove': canSelfApprove,
        'isActive': isActive,
      };
}

/// Response from `POST /api/v1/auth/login` and `POST /api/v1/auth/refresh`.
class AuthResponse {
  const AuthResponse({
    required this.accessToken,
    required this.expiresInSeconds,
    required this.refreshToken,
    required this.user,
  });

  final String accessToken;
  final int expiresInSeconds;
  final String refreshToken;
  final UserProfile user;

  factory AuthResponse.fromJson(Map<String, dynamic> json) {
    final userJson = json['user'];
    return AuthResponse(
      accessToken: json['accessToken']?.toString() ?? '',
      expiresInSeconds: _parseInt(json['expiresInSeconds'], 900),
      refreshToken: json['refreshToken']?.toString() ?? '',
      user: userJson is Map<String, dynamic>
          ? UserProfile.fromJson(userJson)
          : const UserProfile(
              id: '',
              username: '',
              role: 'User',
              canSelfApprove: false,
            ),
    );
  }
}

/// Device returned by `GET /api/v1/devices/mine`.
class DeviceDto {
  const DeviceDto({
    required this.id,
    required this.name,
    this.hostname,
    this.lanIp,
    this.netBirdIp,
    this.osType = OsType.unknown,
    this.osVersion,
    this.clientKind = ClientKind.lanOnly,
    this.agentVersion,
    this.firewallActive = false,
    this.dnsLocked = false,
    this.ownerUserId,
    this.overrideMode = 'Inherit',
    this.maintenanceBypassUntilUtc,
    this.isManagedAgent = false,
    this.lastSeenUtc,
    this.onlineOverride,
  });

  final String id;
  final String name;
  final String? hostname;
  final String? lanIp;
  final String? netBirdIp;
  final OsType osType;
  final String? osVersion;
  final ClientKind clientKind;
  final String? agentVersion;
  final bool firewallActive;
  final bool dnsLocked;
  final String? ownerUserId;
  final String overrideMode;
  final DateTime? maintenanceBypassUntilUtc;
  final bool isManagedAgent;
  final DateTime? lastSeenUtc;
  final bool? onlineOverride;

  /// Considers a device online if last seen within 2 minutes (or WS override).
  bool isOnline([DateTime? nowUtc]) {
    if (onlineOverride != null) return onlineOverride!;
    final seen = lastSeenUtc;
    if (seen == null) return false;
    final now = (nowUtc ?? DateTime.now().toUtc());
    final diffSeconds = now.difference(seen).inSeconds;
    return diffSeconds >= -30 && diffSeconds <= 120;
  }

  DeviceDto copyWith({
    String? name,
    String? overrideMode,
    DateTime? maintenanceBypassUntilUtc,
    bool? onlineOverride,
    DateTime? lastSeenUtc,
  }) {
    return DeviceDto(
      id: id,
      name: name ?? this.name,
      hostname: hostname,
      lanIp: lanIp,
      netBirdIp: netBirdIp,
      osType: osType,
      osVersion: osVersion,
      clientKind: clientKind,
      agentVersion: agentVersion,
      firewallActive: firewallActive,
      dnsLocked: dnsLocked,
      ownerUserId: ownerUserId,
      overrideMode: overrideMode ?? this.overrideMode,
      maintenanceBypassUntilUtc:
          maintenanceBypassUntilUtc ?? this.maintenanceBypassUntilUtc,
      isManagedAgent: isManagedAgent,
      lastSeenUtc: lastSeenUtc ?? this.lastSeenUtc,
      onlineOverride: onlineOverride ?? this.onlineOverride,
    );
  }

  factory DeviceDto.fromJson(Map<String, dynamic> json) {
    return DeviceDto(
      id: json['id']?.toString() ?? '',
      name: json['name']?.toString() ?? 'Unnamed Device',
      hostname: json['hostname']?.toString(),
      lanIp: json['lanIp']?.toString(),
      netBirdIp: json['netBirdIp']?.toString(),
      osType: OsType.parse(json['osType']),
      osVersion: json['osVersion']?.toString(),
      clientKind: ClientKind.parse(json['clientKind']),
      agentVersion: json['agentVersion']?.toString(),
      firewallActive: _parseBool(json['firewallActive']),
      dnsLocked: _parseBool(json['dnsLocked']),
      ownerUserId: json['ownerUserId']?.toString(),
      overrideMode: json['overrideMode']?.toString() ?? 'Inherit',
      maintenanceBypassUntilUtc: _parseDate(json['maintenanceBypassUntilUtc']),
      isManagedAgent: _parseBool(json['isManagedAgent']),
      lastSeenUtc: _parseDate(json['lastSeenUtc']),
    );
  }
}

/// Request body for `POST /api/v1/devices/register`.
class RegisterDeviceRequest {
  const RegisterDeviceRequest({
    required this.name,
    this.hostname,
    this.lanIp,
    this.netBirdIp,
    this.osType = OsType.android,
    this.osVersion,
    this.clientKind = ClientKind.mobileApp,
    this.agentVersion = '0.1.0',
  });

  final String name;
  final String? hostname;
  final String? lanIp;
  final String? netBirdIp;
  final OsType osType;
  final String? osVersion;
  final ClientKind clientKind;
  final String? agentVersion;

  Map<String, dynamic> toJson() => {
        'name': name,
        if (hostname != null) 'hostname': hostname,
        if (lanIp != null) 'lanIp': lanIp,
        if (netBirdIp != null) 'netBirdIp': netBirdIp,
        'osType': osType.apiValue,
        if (osVersion != null) 'osVersion': osVersion,
        'clientKind': clientKind.apiValue,
        if (agentVersion != null) 'agentVersion': agentVersion,
      };
}

/// Response from `POST /api/v1/devices/register`.
class RegisteredDeviceResponse {
  const RegisteredDeviceResponse({
    required this.id,
    required this.name,
    this.lanIp,
    this.netBirdIp,
    this.overrideMode = 'Inherit',
  });

  final String id;
  final String name;
  final String? lanIp;
  final String? netBirdIp;
  final String overrideMode;

  factory RegisteredDeviceResponse.fromJson(Map<String, dynamic> json) {
    return RegisteredDeviceResponse(
      id: json['id']?.toString() ?? '',
      name: json['name']?.toString() ?? '',
      lanIp: json['lanIp']?.toString(),
      netBirdIp: json['netBirdIp']?.toString(),
      overrideMode: json['overrideMode']?.toString() ?? 'Inherit',
    );
  }
}

/// Request body for `POST /api/v1/devices/{id}/heartbeat`.
class HeartbeatRequest {
  const HeartbeatRequest({
    this.lanIp,
    this.netBirdIp,
    this.agentVersion,
    this.firewallActive = false,
    this.dnsLocked = false,
  });

  final String? lanIp;
  final String? netBirdIp;
  final String? agentVersion;
  final bool firewallActive;
  final bool dnsLocked;

  Map<String, dynamic> toJson() => {
        if (lanIp != null) 'lanIp': lanIp,
        if (netBirdIp != null) 'netBirdIp': netBirdIp,
        if (agentVersion != null) 'agentVersion': agentVersion,
        'firewallActive': firewallActive,
        'dnsLocked': dnsLocked,
      };
}

/// DNS Rule returned by `GET /api/v1/rules` and `POST /api/v1/rules` (201).
class DnsRuleDto {
  const DnsRuleDto({
    required this.id,
    required this.pattern,
    this.matchType = DomainMatchType.wildcard,
    this.action = RuleAction.allow,
    this.scope = RuleScope.device,
    this.deviceId,
    this.userId,
    this.createdByUserId,
    this.canDelete,
    this.presetKey,
    this.expiresAtUtc,
    this.note,
    this.isEnabled = true,
    this.createdAtUtc,
  });

  final String id;
  final String pattern;
  final DomainMatchType matchType;
  final RuleAction action;
  final RuleScope scope;
  final String? deviceId;
  final String? userId;
  final String? createdByUserId;
  final bool? canDelete;
  final String? presetKey;
  final DateTime? expiresAtUtc;
  final String? note;
  final bool isEnabled;
  final DateTime? createdAtUtc;

  bool get isExpired =>
      expiresAtUtc != null && expiresAtUtc!.isBefore(DateTime.now().toUtc());

  bool canBeDeletedBy(UserProfile? user) {
    if (user == null) return false;
    if (canDelete != null) return canDelete!;
    if (user.isAdmin) return true;
    if (scope.isGlobal) return false;
    // Fail closed when server ownership metadata is absent
    return createdByUserId != null && createdByUserId == user.id;
  }

  factory DnsRuleDto.fromJson(Map<String, dynamic> json) {
    return DnsRuleDto(
      id: json['id']?.toString() ?? '',
      pattern: json['pattern']?.toString() ?? '',
      matchType: DomainMatchType.parse(json['matchType']),
      action: RuleAction.parse(json['action']),
      scope: RuleScope.parse(json['scope']),
      deviceId: json['deviceId']?.toString(),
      userId: json['userId']?.toString(),
      createdByUserId: json['createdByUserId']?.toString(),
      canDelete: json.containsKey('canDelete') && json['canDelete'] != null
          ? _parseBool(json['canDelete'])
          : null,
      presetKey: json['presetKey']?.toString(),
      expiresAtUtc: _parseDate(json['expiresAtUtc']),
      note: json['note']?.toString(),
      isEnabled: _parseBool(json['isEnabled'], true),
      createdAtUtc: _parseDate(json['createdAtUtc']),
    );
  }
}

/// Request body for `POST /api/v1/rules`.
class CreateRuleRequest {
  const CreateRuleRequest({
    required this.pattern,
    this.matchType = DomainMatchType.wildcard,
    this.action = RuleAction.allow,
    this.scope = RuleScope.device,
    this.deviceId,
    this.durationMinutes,
    this.note,
  });

  final String pattern;
  final DomainMatchType matchType;
  final RuleAction action;
  final RuleScope scope;
  final String? deviceId;
  final int? durationMinutes;
  final String? note;

  Map<String, dynamic> toJson() => {
        'pattern': pattern.trim(),
        'matchType': matchType.apiValue,
        'action': action.apiValue,
        'scope': scope.apiValue,
        if (deviceId != null) 'deviceId': deviceId,
        'durationMinutes': durationMinutes,
        if (note != null && note!.trim().isNotEmpty) 'note': note!.trim(),
      };
}

/// Returned on `202 Accepted` when a request-only user submits an Allow rule.
class ApprovalRequestDto {
  const ApprovalRequestDto({
    required this.requestId,
    required this.status,
    required this.domain,
    this.deviceId,
  });

  final String requestId;
  final String status;
  final String domain;
  final String? deviceId;

  factory ApprovalRequestDto.fromJson(Map<String, dynamic> json) {
    return ApprovalRequestDto(
      requestId: json['requestId']?.toString() ?? json['id']?.toString() ?? '',
      status: json['status']?.toString() ?? 'Pending',
      domain: json['domain']?.toString() ?? '',
      deviceId: json['deviceId']?.toString(),
    );
  }
}

/// Explicit outcome union for `POST /api/v1/rules` (`201` vs `202` vs `403`).
sealed class CreateRuleResult {
  const CreateRuleResult();
}

final class RuleCreated extends CreateRuleResult {
  const RuleCreated(this.rule);
  final DnsRuleDto rule;
}

final class ApprovalRequested extends CreateRuleResult {
  const ApprovalRequested(this.request);
  final ApprovalRequestDto request;
}

final class RuleForbidden extends CreateRuleResult {
  const RuleForbidden(this.message);
  final String message;
}

/// Service preset returned by `GET /api/v1/presets`.
class ServicePresetDto {
  const ServicePresetDto({
    required this.key,
    required this.displayName,
    required this.category,
    required this.description,
    required this.domains,
  });

  final String key;
  final String displayName;
  final String category;
  final String description;
  final List<String> domains;

  factory ServicePresetDto.fromJson(Map<String, dynamic> json) {
    final rawDomains = json['domains'];
    return ServicePresetDto(
      key: json['key']?.toString() ?? '',
      displayName: json['displayName']?.toString() ?? '',
      category: json['category']?.toString() ?? 'Home',
      description: json['description']?.toString() ?? '',
      domains: rawDomains is List
          ? rawDomains.map((e) => e.toString()).toList()
          : const [],
    );
  }
}

/// Request body for `POST /api/v1/presets/{key}/toggle`.
class TogglePresetRequest {
  const TogglePresetRequest({
    required this.enabled,
    this.scope = RuleScope.device,
    this.deviceId,
    this.durationMinutes,
  });

  final bool enabled;
  final RuleScope scope;
  final String? deviceId;
  final int? durationMinutes;

  Map<String, dynamic> toJson() => {
        'enabled': enabled,
        'scope': scope.apiValue,
        if (deviceId != null) 'deviceId': deviceId,
        'durationMinutes': durationMinutes,
      };
}

/// Response body for `POST /api/v1/presets/{key}/toggle`.
class TogglePresetResponse {
  const TogglePresetResponse({
    required this.preset,
    required this.enabled,
    required this.count,
    required this.domains,
  });

  final String preset;
  final bool enabled;
  final int count;
  final List<String> domains;

  factory TogglePresetResponse.fromJson(Map<String, dynamic> json) {
    final rawDomains = json['domains'];
    return TogglePresetResponse(
      preset: json['preset']?.toString() ?? '',
      enabled: _parseBool(json['enabled']),
      count: _parseInt(json['count']),
      domains: rawDomains is List
          ? rawDomains.map((e) => e.toString()).toList()
          : const [],
    );
  }
}

/// Traffic log entry from `GET /api/v1/traffic/recent` or `dns.query` WS event.
class TrafficLogDto {
  const TrafficLogDto({
    this.id,
    required this.timestampUtc,
    required this.clientIp,
    this.deviceId,
    required this.domain,
    required this.queryType,
    required this.actionTaken,
    this.reason,
    this.matchedRuleId,
    this.latencyMs = 0,
  });

  final String? id;
  final DateTime timestampUtc;
  final String clientIp;
  final String? deviceId;
  final String domain;
  final String queryType;
  final RuleAction actionTaken;
  final String? reason;
  final String? matchedRuleId;
  final double latencyMs;

  bool get isBlocked => actionTaken == RuleAction.deny;

  factory TrafficLogDto.fromJson(Map<String, dynamic> json) {
    return TrafficLogDto(
      id: json['id']?.toString(),
      timestampUtc: _parseDate(json['timestampUtc']) ?? DateTime.now().toUtc(),
      clientIp: json['clientIp']?.toString() ?? '',
      deviceId: json['deviceId']?.toString(),
      domain: json['domain']?.toString() ?? '',
      queryType: json['queryType']?.toString() ?? 'A',
      actionTaken: RuleAction.parse(json['actionTaken']),
      reason: json['reason']?.toString(),
      matchedRuleId: json['matchedRuleId']?.toString(),
      latencyMs: _parseDouble(json['latencyMs']),
    );
  }

  /// Creates a [TrafficLogDto] from a `dns.query` WebSocket envelope.
  factory TrafficLogDto.fromWsEnvelope(WsEnvelope envelope) {
    final p = envelope.payload;
    return TrafficLogDto(
      timestampUtc: envelope.timestampUtc,
      clientIp: p['clientIp']?.toString() ?? '',
      deviceId: envelope.deviceId ?? p['deviceId']?.toString(),
      domain: p['domain']?.toString() ?? '',
      queryType: p['queryType']?.toString() ?? 'A',
      actionTaken: RuleAction.parse(p['actionTaken']),
      reason: p['reason']?.toString(),
      latencyMs: _parseDouble(p['latencyMs']),
    );
  }
}

/// Real-time WebSocket event envelope from `/ws/events`.
class WsEnvelope {
  const WsEnvelope({
    required this.type,
    required this.timestampUtc,
    this.deviceId,
    this.ownerUserId,
    required this.payload,
  });

  final String type;
  final DateTime timestampUtc;
  final String? deviceId;
  final String? ownerUserId;
  final Map<String, dynamic> payload;

  factory WsEnvelope.fromJson(Map<String, dynamic> json) {
    final rawPayload = json['payload'];
    return WsEnvelope(
      type: json['type']?.toString() ?? '',
      timestampUtc: _parseDate(json['timestampUtc']) ?? DateTime.now().toUtc(),
      deviceId: json['deviceId']?.toString(),
      ownerUserId: json['ownerUserId']?.toString(),
      payload: rawPayload is Map<String, dynamic>
          ? rawPayload
          : rawPayload is Map
              ? rawPayload.map((k, v) => MapEntry(k.toString(), v))
              : const <String, dynamic>{},
    );
  }
}
