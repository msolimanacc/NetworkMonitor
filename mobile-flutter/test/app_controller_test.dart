import 'dart:convert';

import 'package:flutter_test/flutter_test.dart';
import 'package:http/http.dart' as http;
import 'package:http/testing.dart';
import 'package:network_monitor/models/api_models.dart';
import 'package:network_monitor/services/api_client.dart';
import 'package:network_monitor/services/realtime_service.dart';
import 'package:network_monitor/services/token_storage.dart';
import 'package:network_monitor/state/app_controller.dart';

AppController _makeController(MockClient client, {StoredSession? session}) {
  final storage = InMemoryTokenStorage(initialSession: session);
  final api = ApiClient(
    tokenStorage: storage,
    httpClient: client,
    initialBaseUrl: 'http://100.64.0.10:8080',
  );
  final realtime = RealtimeService();
  return AppController(apiClient: api, realtimeService: realtime);
}

void main() {
  group('AppController', () {
    test('caps live feed at 200 items with newest first', () {
      final controller = _makeController(
        MockClient((_) async => http.Response('{}', 200)),
      );

      for (var i = 0; i < 250; i++) {
        controller.prependFeedItem(
          TrafficLogDto.fromWsEnvelope(
            WsEnvelope(
              type: 'dns.query',
              timestampUtc: DateTime.utc(2026, 12, 19, 18, 0, i % 60),
              deviceId: 'd-1',
              payload: {
                'clientIp': '192.0.2.42',
                'domain': 'host-$i.example.com',
                'queryType': 'A',
                'actionTaken': i.isEven ? 'Deny' : 'Allow',
                'reason': 'test',
                'latencyMs': 2.5,
              },
            ),
          ),
        );
      }

      expect(controller.feed.length, AppController.maxFeedItems);
      expect(controller.feed.first.domain, 'host-249.example.com');
      expect(controller.feed.last.domain, 'host-50.example.com');

      controller.dispose();
      controller.realtimeService.dispose();
    });

    test('checkHealth parses /api/v1/health response', () async {
      final controller = _makeController(
        MockClient((req) async {
          expect(req.url.path, '/api/v1/health');
          return http.Response(
            jsonEncode({
              'status': 'ok',
              'masterMode': 'Lockdown',
              'dnsEnabled': true,
              'dnsPort': 53,
              'serverTimeUtc': '2026-12-19T18:00:00Z',
            }),
            200,
          );
        }),
      );

      final ok = await controller.checkHealth();
      expect(ok, isTrue);
      expect(controller.health, isNotNull);
      expect(controller.health!.dnsEnabled, isTrue);
      expect(controller.health!.dnsPort, 53);
      expect(controller.masterMode, 'Lockdown');
      expect(controller.healthLatencyMs, isNotNull);

      controller.dispose();
      controller.realtimeService.dispose();
    });

    test('logout clears state and revokes token', () async {
      var logoutCalled = false;
      final controller = _makeController(
        MockClient((req) async {
          switch (req.url.path) {
            case '/api/v1/auth/login':
              return http.Response(
                jsonEncode({
                  'accessToken': 'jwt',
                  'expiresInSeconds': 900,
                  'refreshToken': 'ref',
                  'user': {
                    'id': 'u-1',
                    'username': 'alice',
                    'role': 'User',
                    'canSelfApprove': true,
                  },
                }),
                200,
              );
            case '/api/v1/auth/logout':
              logoutCalled = true;
              return http.Response('', 204);
            case '/api/v1/health':
              return http.Response(
                jsonEncode({
                  'status': 'ok',
                  'masterMode': 'Strict',
                  'dnsEnabled': true,
                  'dnsPort': 53,
                  'serverTimeUtc': '2026-12-19T18:00:00Z',
                }),
                200,
              );
            case '/api/v1/devices/mine':
              return http.Response(
                jsonEncode([
                  {'id': 'd-1', 'name': 'Pixel 8', 'osType': 'Android'},
                ]),
                200,
              );
            case '/api/v1/rules':
            case '/api/v1/presets':
            case '/api/v1/traffic/recent':
              return http.Response('[]', 200);
            default:
              return http.Response('not found', 404);
          }
        }),
      );

      final loggedIn = await controller.login(
        serverUrl: 'http://100.64.0.10:8080',
        username: 'alice',
        password: 'secret',
      );
      expect(loggedIn, isTrue);
      expect(controller.isAuthenticated, isTrue);
      expect(controller.devices, hasLength(1));

      await controller.logout();
      expect(logoutCalled, isTrue);
      expect(controller.isAuthenticated, isFalse);
      expect(controller.user, isNull);
      expect(controller.devices, isEmpty);
      expect(controller.rules, isEmpty);
      expect(controller.presets, isEmpty);
      expect(controller.feed, isEmpty);
      expect(controller.health, isNull);

      controller.dispose();
      controller.realtimeService.dispose();
    });
  });
}
