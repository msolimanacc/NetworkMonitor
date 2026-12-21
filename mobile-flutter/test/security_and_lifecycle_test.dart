import 'dart:async';
import 'dart:convert';

import 'package:flutter_test/flutter_test.dart';
import 'package:http/http.dart' as http;
import 'package:http/testing.dart';
import 'package:network_monitor/models/api_models.dart';
import 'package:network_monitor/services/api_client.dart';
import 'package:network_monitor/services/realtime_service.dart';
import 'package:network_monitor/services/token_storage.dart';
import 'package:network_monitor/state/app_controller.dart';
import 'package:web_socket_channel/web_socket_channel.dart';

class _FakeWebSocketChannel extends Fake implements WebSocketChannel {
  _FakeWebSocketChannel({Completer<void>? readyCompleter})
      : _ready = readyCompleter ?? (Completer<void>()..complete());

  final Completer<void> _ready;
  final _incoming = StreamController<dynamic>.broadcast();
  final _outgoing = StreamController<dynamic>.broadcast();

  void push(String message) => _incoming.add(message);

  Future<void> close() async {
    if (!_outgoing.isClosed) await _outgoing.close();
    if (!_incoming.isClosed) await _incoming.close();
  }

  @override
  Future<void> get ready => _ready.future;

  @override
  Stream<dynamic> get stream => _incoming.stream;

  @override
  WebSocketSink get sink => _FakeWebSocketSink(_outgoing, _incoming);

  @override
  int? get closeCode => null;

  @override
  String? get closeReason => null;

  @override
  String? get protocol => null;
}

class _FakeWebSocketSink extends Fake implements WebSocketSink {
  _FakeWebSocketSink(this._out, this._in);
  final StreamController<dynamic> _out;
  final StreamController<dynamic> _in;

  @override
  void add(dynamic data) => _out.add(data);

  @override
  void addError(Object error, [StackTrace? stackTrace]) =>
      _out.addError(error, stackTrace);

  @override
  Future<dynamic> addStream(Stream<dynamic> stream) => _out.addStream(stream);

  @override
  Future<dynamic> close([int? closeCode, String? closeReason]) async {
    if (!_out.isClosed) await _out.close();
    if (!_in.isClosed) await _in.close();
  }

  @override
  Future<dynamic> get done => _out.done;
}

void main() {
  group('URL validation & malformed responses', () {
    test('normalizeBaseUrl defaults to https and rejects invalid schemes', () {
      expect(
        ApiClient.normalizeBaseUrl('netmon.example.com/'),
        'https://netmon.example.com',
      );
      expect(
        ApiClient.normalizeBaseUrl('http://192.0.2.10:8080/'),
        'http://192.0.2.10:8080',
      );
      expect(
        () => ApiClient.normalizeBaseUrl('ftp://example.com'),
        throwsA(isA<ApiException>()),
      );
      expect(
        () => ApiClient.normalizeBaseUrl('https://user:pass@example.com'),
        throwsA(isA<ApiException>()),
      );
      expect(
        () => ApiClient.normalizeBaseUrl('https://example.com?x=1'),
        throwsA(isA<ApiException>()),
      );
    });

    test('malformed 200 HTML response throws ApiException', () async {
      final storage = InMemoryTokenStorage();
      final client = MockClient(
        (_) async => http.Response('<html>captive portal</html>', 200),
      );
      final api = ApiClient(tokenStorage: storage, httpClient: client);
      await expectLater(
        api.getHealth(serverUrlOverride: 'https://netmon.example.com'),
        throwsA(isA<ApiException>()),
      );
    });

    test('rejects empty tokens in login response', () async {
      final storage = InMemoryTokenStorage();
      final client = MockClient(
        (_) async => http.Response(
          jsonEncode({'accessToken': '', 'refreshToken': ''}),
          200,
        ),
      );
      final api = ApiClient(tokenStorage: storage, httpClient: client);
      await expectLater(
        api.login(
          serverUrl: 'https://netmon.example.com',
          username: 'alice',
          password: 'secret',
        ),
        throwsA(isA<ApiException>()),
      );
      expect(await storage.readSession(), isNull);
    });
  });

  group('Session epoch race protection', () {
    test('logout during in-flight refresh does not re-persist old tokens',
        () async {
      final storage = InMemoryTokenStorage(
        initialSession: const StoredSession(
          serverUrl: 'https://netmon.example.com',
          accessToken: 'expired',
          refreshToken: 'old-rt',
        ),
      );
      final refreshCompleter = Completer<http.Response>();

      final client = MockClient((req) async {
        if (req.url.path == '/api/v1/auth/refresh') {
          return refreshCompleter.future;
        }
        return http.Response('', 204);
      });

      final api = ApiClient(tokenStorage: storage, httpClient: client);
      final refreshFuture = api.refreshToken();
      await Future<void>.delayed(Duration.zero);

      // User logs out while refresh is still awaiting the network
      await api.logout();

      // Now the stale refresh completes with new tokens
      refreshCompleter.complete(
        http.Response(
          jsonEncode({
            'accessToken': 'stale-new-jwt',
            'expiresInSeconds': 900,
            'refreshToken': 'stale-new-rt',
            'user': {
              'id': 'u-1',
              'username': 'alice',
              'role': 'User',
              'canSelfApprove': true,
            },
          }),
          200,
        ),
      );

      final refreshed = await refreshFuture;
      expect(refreshed, isFalse);
      expect(await storage.readSession(), isNull);
      expect(api.currentSession, isNull);
    });

    test('new user refresh starts fresh request after prior user logout',
        () async {
      final storage = InMemoryTokenStorage(
        initialSession: const StoredSession(
          serverUrl: 'https://netmon.example.com',
          accessToken: 'expired-a',
          refreshToken: 'rt-a',
        ),
      );
      final userARefresh = Completer<http.Response>();
      var refreshCalls = 0;

      final client = MockClient((req) async {
        if (req.url.path == '/api/v1/auth/refresh') {
          refreshCalls++;
          final body = jsonDecode(req.body) as Map<String, dynamic>;
          if (body['refreshToken'] == 'rt-a') {
            return userARefresh.future;
          }
          return http.Response(
            jsonEncode({
              'accessToken': 'jwt-b-new',
              'expiresInSeconds': 900,
              'refreshToken': 'rt-b-new',
              'user': {
                'id': 'u-b',
                'username': 'bob',
                'role': 'User',
                'canSelfApprove': true,
              },
            }),
            200,
          );
        }
        if (req.url.path == '/api/v1/auth/login') {
          return http.Response(
            jsonEncode({
              'accessToken': 'jwt-b-old',
              'expiresInSeconds': 900,
              'refreshToken': 'rt-b',
              'user': {
                'id': 'u-b',
                'username': 'bob',
                'role': 'User',
                'canSelfApprove': true,
              },
            }),
            200,
          );
        }
        return http.Response('', 204);
      });

      final api = ApiClient(tokenStorage: storage, httpClient: client);
      final refreshAFuture = api.refreshToken();
      await Future<void>.delayed(Duration.zero);

      await api.logout();
      await api.login(
        serverUrl: 'https://netmon.example.com',
        username: 'bob',
        password: 'pw',
      );

      // User B refresh MUST NOT inherit User A's hanging future
      final refreshedB = await api.refreshToken();
      expect(refreshedB, isTrue);
      expect(refreshCalls, 2);
      expect(api.currentSession?.accessToken, 'jwt-b-new');

      userARefresh.complete(http.Response('', 401));
      expect(await refreshAFuture, isFalse);
      expect(api.currentSession?.accessToken, 'jwt-b-new');
    });

    test('logout during in-flight login prevents session persistence',
        () async {
      final storage = InMemoryTokenStorage();
      final loginCompleter = Completer<http.Response>();

      final client = MockClient((req) async {
        if (req.url.path == '/api/v1/auth/login') {
          return loginCompleter.future;
        }
        return http.Response('', 204);
      });

      final api = ApiClient(tokenStorage: storage, httpClient: client);
      final loginFuture = api.login(
        serverUrl: 'https://netmon.example.com',
        username: 'alice',
        password: 'pw',
      );
      await Future<void>.delayed(Duration.zero);

      await api.logout();
      loginCompleter.complete(
        http.Response(
          jsonEncode({
            'accessToken': 'jwt-cancelled',
            'expiresInSeconds': 900,
            'refreshToken': 'rt-cancelled',
            'user': {
              'id': 'u-a',
              'username': 'alice',
              'role': 'User',
              'canSelfApprove': true,
            },
          }),
          200,
        ),
      );

      await expectLater(loginFuture, throwsA(isA<ApiException>()));
      expect(await storage.readSession(), isNull);
    });
  });

  group('RealtimeService security & lifecycle', () {
    test('buildEventsUri strips userInfo, query, and fragment', () {
      final uri = RealtimeService.buildEventsUri(
        'https://user:pass@netmon.example.com:8443/app/?access_token=leak#frag',
      );
      expect(uri.toString(), 'wss://netmon.example.com:8443/app/ws/events');
      expect(uri.userInfo, isEmpty);
      expect(uri.hasQuery, isFalse);
      expect(uri.hasFragment, isFalse);
    });

    test('buildEventsUri strips credentials and sends Authorization header',
        () async {
      Uri? capturedUri;
      Map<String, dynamic>? capturedHeaders;
      final readyCompleter = Completer<void>();
      late _FakeWebSocketChannel fakeChannel;

      final realtime = RealtimeService(
        channelFactory: (uri, {headers}) {
          capturedUri = uri;
          capturedHeaders = headers;
          fakeChannel = _FakeWebSocketChannel(readyCompleter: readyCompleter);
          addTearDown(fakeChannel.close);
          return fakeChannel;
        },
      );

      realtime.connect(
        serverUrl: 'https://netmon.example.com',
        accessToken: 'secret-jwt-123',
      );

      expect(capturedUri.toString(), 'wss://netmon.example.com/ws/events');
      expect(capturedUri!.queryParameters.containsKey('access_token'), isFalse);
      expect(capturedHeaders?['Authorization'], 'Bearer secret-jwt-123');
      // Must NOT mark connected before channel.ready completes
      expect(realtime.isConnected, isFalse);

      readyCompleter.complete();
      await Future<void>.delayed(Duration.zero);
      expect(realtime.isConnected, isTrue);

      final events = <WsEnvelope>[];
      final sub = realtime.events.listen(events.add);
      fakeChannel.push('not-json');
      fakeChannel.push(jsonEncode({
        'type': 'mode.changed',
        'timestampUtc': '2026-12-19T18:00:00Z',
        'payload': {'masterMode': 'Lockdown'},
      }));
      await Future<void>.delayed(Duration.zero);
      expect(events, hasLength(1));
      expect(events.first.type, 'mode.changed');

      await sub.cancel();
      realtime.dispose();
    });
  });

  group('ApiModels fail-safe behavior', () {
    test('RuleAction.parse fails safe to deny and canBeDeletedBy fails closed',
        () {
      expect(RuleAction.parse('unexpected-value'), RuleAction.deny);
      expect(RuleAction.parse('Allow'), RuleAction.allow);

      const user = UserProfile(
        id: 'u-1',
        username: 'alice',
        role: 'User',
        canSelfApprove: true,
      );
      const unknownOwner = DnsRuleDto(
        id: 'r-1',
        pattern: 'example.com',
        scope: RuleScope.device,
      );
      expect(unknownOwner.canBeDeletedBy(user), isFalse);

      const adminDenied = DnsRuleDto(
        id: 'r-2',
        pattern: 'bad.com',
        scope: RuleScope.user,
        userId: 'u-1',
        createdByUserId: 'admin-1',
        canDelete: false,
      );
      expect(adminDenied.canBeDeletedBy(user), isFalse);

      const ownRule = DnsRuleDto(
        id: 'r-3',
        pattern: 'ok.com',
        scope: RuleScope.device,
        createdByUserId: 'u-1',
      );
      expect(ownRule.canBeDeletedBy(user), isTrue);
    });

    test('DeviceDto.isOnline rejects far-future timestamps', () {
      final now = DateTime.utc(2026, 12, 19, 18, 0, 0);
      final farFuture = DeviceDto(
        id: 'd-1',
        name: 'Skewed',
        lastSeenUtc: now.add(const Duration(seconds: 90)),
      );
      expect(farFuture.isOnline(now), isFalse);

      final recent = DeviceDto(
        id: 'd-2',
        name: 'Recent',
        lastSeenUtc: now.subtract(const Duration(seconds: 60)),
      );
      expect(recent.isOnline(now), isTrue);
    });
  });

  group('AppController error handling', () {
    test('createRule catches non-ApiException errors and surfaces message',
        () async {
      final storage = InMemoryTokenStorage(
        initialSession: const StoredSession(
          serverUrl: 'https://netmon.example.com',
          accessToken: 'jwt',
          refreshToken: 'rt',
        ),
      );
      final client = MockClient((_) async => throw Exception('socket reset'));
      final api = ApiClient(tokenStorage: storage, httpClient: client);
      final realtime = RealtimeService();
      final controller = AppController(
        apiClient: api,
        realtimeService: realtime,
      );

      final result = await controller.allowDomain(domain: 'example.com');
      expect(result, isNull);
      expect(controller.errorMessage, contains('socket reset'));

      controller.dispose();
      realtime.dispose();
    });
  });
}
