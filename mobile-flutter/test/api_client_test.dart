import 'dart:convert';

import 'package:flutter_test/flutter_test.dart';
import 'package:http/http.dart' as http;
import 'package:http/testing.dart';
import 'package:network_monitor/models/api_models.dart';
import 'package:network_monitor/services/api_client.dart';
import 'package:network_monitor/services/token_storage.dart';

void main() {
  group('ApiClient', () {
    test('login stores tokens and user profile', () async {
      final storage = InMemoryTokenStorage();
      final mockClient = MockClient((req) async {
        expect(req.method, 'POST');
        expect(req.url.toString(), 'http://100.64.0.10:8080/api/v1/auth/login');
        final body = jsonDecode(req.body) as Map<String, dynamic>;
        expect(body['username'], 'alice');
        expect(body['password'], 'secret');
        expect(body['deviceName'], 'Pixel 8');

        return http.Response(
          jsonEncode({
            'accessToken': 'jwt-1',
            'expiresInSeconds': 900,
            'refreshToken': 'ref-1',
            'user': {
              'id': 'u-1',
              'username': 'alice',
              'role': 'User',
              'canSelfApprove': true,
            },
          }),
          200,
        );
      });

      final api = ApiClient(tokenStorage: storage, httpClient: mockClient);
      final auth = await api.login(
        serverUrl: 'http://100.64.0.10:8080/',
        username: 'alice',
        password: 'secret',
        deviceName: 'Pixel 8',
      );

      expect(auth.accessToken, 'jwt-1');
      expect(auth.refreshToken, 'ref-1');
      expect(auth.user.username, 'alice');
      expect(auth.user.canSelfApprove, isTrue);

      final saved = await storage.readSession();
      expect(saved, isNotNull);
      expect(saved!.serverUrl, 'http://100.64.0.10:8080');
      expect(saved.accessToken, 'jwt-1');
      expect(saved.refreshToken, 'ref-1');
    });

    test('retries authenticated request once after 401 token refresh', () async {
      final storage = InMemoryTokenStorage(
        initialSession: const StoredSession(
          serverUrl: 'http://100.64.0.10:8080',
          accessToken: 'expired-jwt',
          refreshToken: 'old-ref',
          deviceName: 'iPad',
          user: UserProfile(
            id: 'u-1',
            username: 'alice',
            role: 'User',
            canSelfApprove: true,
          ),
        ),
      );

      var devicesCalls = 0;
      var refreshCalls = 0;

      final mockClient = MockClient((req) async {
        if (req.url.path == '/api/v1/devices/mine') {
          devicesCalls++;
          if (req.headers['Authorization'] == 'Bearer expired-jwt') {
            return http.Response(jsonEncode({'error': 'expired'}), 401);
          }
          expect(req.headers['Authorization'], 'Bearer fresh-jwt');
          return http.Response(
            jsonEncode([
              {
                'id': 'd-1',
                'name': 'Alice iPad',
                'osType': 'iOS',
                'clientKind': 'MobileApp',
                'overrideMode': 'Inherit',
                'firewallActive': false,
                'dnsLocked': false,
                'isManagedAgent': false,
                'lastSeenUtc': DateTime.now().toUtc().toIso8601String(),
              },
            ]),
            200,
          );
        }

        if (req.url.path == '/api/v1/auth/refresh') {
          refreshCalls++;
          final body = jsonDecode(req.body) as Map<String, dynamic>;
          expect(body['refreshToken'], 'old-ref');
          return http.Response(
            jsonEncode({
              'accessToken': 'fresh-jwt',
              'expiresInSeconds': 900,
              'refreshToken': 'new-ref',
              'user': {
                'id': 'u-1',
                'username': 'alice',
                'role': 'User',
                'canSelfApprove': true,
              },
            }),
            200,
          );
        }

        return http.Response('unexpected', 500);
      });

      final api = ApiClient(tokenStorage: storage, httpClient: mockClient);
      final devices = await api.getMyDevices();

      expect(devicesCalls, 2);
      expect(refreshCalls, 1);
      expect(devices, hasLength(1));
      expect(devices.first.name, 'Alice iPad');
      expect((await storage.readSession())?.refreshToken, 'new-ref');
    });

    test('createRule handles 201 Created, 202 Accepted, and 403 Forbidden',
        () async {
      final storage = InMemoryTokenStorage(
        initialSession: const StoredSession(
          serverUrl: 'http://100.64.0.10:8080',
          accessToken: 'jwt',
          refreshToken: 'ref',
        ),
      );

      var mode = 201;
      final mockClient = MockClient((req) async {
        expect(req.url.path, '/api/v1/rules');
        if (mode == 201) {
          return http.Response(
            jsonEncode({
              'id': 'r-1',
              'pattern': 'docs.example.com',
              'matchType': 'Wildcard',
              'action': 'Allow',
              'scope': 'Device',
              'deviceId': 'd-1',
              'isEnabled': true,
            }),
            201,
          );
        }
        if (mode == 202) {
          return http.Response(
            jsonEncode({
              'requestId': 'req-1',
              'status': 'Pending',
              'domain': 'game.example.com',
              'deviceId': 'd-1',
            }),
            202,
          );
        }
        return http.Response(
          jsonEncode({
            'error':
                "Domain 'bad.example' is hard-blocked by Admin rule 'bad.example'.",
          }),
          403,
        );
      });

      final api = ApiClient(tokenStorage: storage, httpClient: mockClient);

      mode = 201;
      final r201 = await api.createRule(
        const CreateRuleRequest(
          pattern: 'docs.example.com',
          deviceId: 'd-1',
          durationMinutes: 60,
        ),
      );
      expect(r201, isA<RuleCreated>());
      expect((r201 as RuleCreated).rule.pattern, 'docs.example.com');

      mode = 202;
      final r202 = await api.createRule(
        const CreateRuleRequest(
          pattern: 'game.example.com',
          deviceId: 'd-1',
          durationMinutes: 60,
        ),
      );
      expect(r202, isA<ApprovalRequested>());
      expect((r202 as ApprovalRequested).request.status, 'Pending');

      mode = 403;
      final r403 = await api.createRule(
        const CreateRuleRequest(pattern: 'bad.example', deviceId: 'd-1'),
      );
      expect(r403, isA<RuleForbidden>());
      expect((r403 as RuleForbidden).message, contains('hard-blocked'));
    });

    test('calls onSessionExpired and clears storage when refresh returns 401',
        () async {
      final storage = InMemoryTokenStorage(
        initialSession: const StoredSession(
          serverUrl: 'http://100.64.0.10:8080',
          accessToken: 'expired',
          refreshToken: 'revoked',
        ),
      );
      var expiredFired = false;

      final mockClient = MockClient((req) async {
        return http.Response(jsonEncode({'error': 'unauthorized'}), 401);
      });

      final api = ApiClient(
        tokenStorage: storage,
        httpClient: mockClient,
        onSessionExpired: () => expiredFired = true,
      );

      await expectLater(api.getMe(), throwsA(isA<ApiException>()));
      expect(expiredFired, isTrue);
      expect(await storage.readSession(), isNull);
    });
  });
}
