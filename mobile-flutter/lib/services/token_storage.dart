import 'dart:convert';

import 'package:flutter/services.dart';
import 'package:flutter_secure_storage/flutter_secure_storage.dart';
import 'package:shared_preferences/shared_preferences.dart';

import '../models/api_models.dart';

/// Persisted authentication session.
class StoredSession {
  const StoredSession({
    required this.serverUrl,
    required this.accessToken,
    required this.refreshToken,
    this.deviceName,
    this.user,
  });

  final String serverUrl;
  final String accessToken;
  final String refreshToken;
  final String? deviceName;
  final UserProfile? user;

  StoredSession copyWith({
    String? serverUrl,
    String? accessToken,
    String? refreshToken,
    String? deviceName,
    UserProfile? user,
  }) {
    return StoredSession(
      serverUrl: serverUrl ?? this.serverUrl,
      accessToken: accessToken ?? this.accessToken,
      refreshToken: refreshToken ?? this.refreshToken,
      deviceName: deviceName ?? this.deviceName,
      user: user ?? this.user,
    );
  }
}

/// Abstract storage contract for JWT/refresh tokens and server URL.
abstract class TokenStorage {
  Future<StoredSession?> readSession();
  Future<void> saveSession(StoredSession session);
  Future<void> clearSession();
  Future<String?> readServerUrl();
  Future<void> saveServerUrl(String serverUrl);
}

/// Production storage backed by Android Keystore / iOS Keychain via
/// `flutter_secure_storage` and non-sensitive server URL in `SharedPreferences`.
class SecureTokenStorage implements TokenStorage {
  SecureTokenStorage({FlutterSecureStorage? secureStorage})
      : _secure = secureStorage ??
            const FlutterSecureStorage(
              iOptions: IOSOptions(
                accessibility: KeychainAccessibility.first_unlock_this_device,
              ),
              aOptions: AndroidOptions(
                encryptedSharedPreferences: true,
              ),
            );

  static const _kAccessToken = 'netmon_access_token';
  static const _kRefreshToken = 'netmon_refresh_token';
  static const _kDeviceName = 'netmon_device_name';
  static const _kUserJson = 'netmon_user_json';
  static const _kServerUrl = 'netmon_server_url';

  final FlutterSecureStorage _secure;

  @override
  Future<StoredSession?> readSession() async {
    try {
      final accessToken = await _secure.read(key: _kAccessToken);
      final refreshToken = await _secure.read(key: _kRefreshToken);
      final serverUrl = await readServerUrl();

      if (serverUrl == null ||
          serverUrl.isEmpty ||
          accessToken == null ||
          accessToken.isEmpty ||
          refreshToken == null ||
          refreshToken.isEmpty) {
        return null;
      }

      final deviceName = await _secure.read(key: _kDeviceName);
      final userRaw = await _secure.read(key: _kUserJson);
      UserProfile? user;
      if (userRaw != null && userRaw.isNotEmpty) {
        try {
          final decoded = jsonDecode(userRaw);
          if (decoded is Map<String, dynamic>) {
            user = UserProfile.fromJson(decoded);
          }
        } catch (_) {
          user = null;
        }
      }

      return StoredSession(
        serverUrl: serverUrl,
        accessToken: accessToken,
        refreshToken: refreshToken,
        deviceName: deviceName,
        user: user,
      );
    } on PlatformException {
      // Corrupted Keystore/Keychain state (e.g., after OS backup restore): wipe safely.
      try {
        await clearSession();
      } catch (_) {
        // Ignore secondary Keystore errors during cleanup.
      }
      return null;
    }
  }

  @override
  Future<void> saveSession(StoredSession session) async {
    await saveServerUrl(session.serverUrl);
    await _secure.write(key: _kAccessToken, value: session.accessToken);
    await _secure.write(key: _kRefreshToken, value: session.refreshToken);
    if (session.deviceName != null) {
      await _secure.write(key: _kDeviceName, value: session.deviceName);
    }
    if (session.user != null) {
      await _secure.write(
        key: _kUserJson,
        value: jsonEncode(session.user!.toJson()),
      );
    }
  }

  @override
  Future<void> clearSession() async {
    await _secure.delete(key: _kAccessToken);
    await _secure.delete(key: _kRefreshToken);
    await _secure.delete(key: _kUserJson);
    await _secure.delete(key: _kDeviceName);
  }

  @override
  Future<String?> readServerUrl() async {
    final prefs = await SharedPreferences.getInstance();
    return prefs.getString(_kServerUrl);
  }

  @override
  Future<void> saveServerUrl(String serverUrl) async {
    final prefs = await SharedPreferences.getInstance();
    await prefs.setString(_kServerUrl, serverUrl);
  }
}

/// Lightweight in-memory implementation for unit and widget tests.
class InMemoryTokenStorage implements TokenStorage {
  InMemoryTokenStorage({StoredSession? initialSession, String? initialUrl})
      : _session = initialSession,
        _serverUrl = initialUrl ?? initialSession?.serverUrl;

  StoredSession? _session;
  String? _serverUrl;

  @override
  Future<StoredSession?> readSession() async => _session;

  @override
  Future<void> saveSession(StoredSession session) async {
    _session = session;
    _serverUrl = session.serverUrl;
  }

  @override
  Future<void> clearSession() async {
    _session = null;
  }

  @override
  Future<String?> readServerUrl() async => _serverUrl;

  @override
  Future<void> saveServerUrl(String serverUrl) async {
    _serverUrl = serverUrl;
  }
}
