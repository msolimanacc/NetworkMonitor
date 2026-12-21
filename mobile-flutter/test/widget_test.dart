import 'dart:convert';

import 'package:material_ui/material_ui.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:http/http.dart' as http;
import 'package:http/testing.dart';
import 'package:network_monitor/main.dart';
import 'package:network_monitor/models/api_models.dart';
import 'package:network_monitor/services/api_client.dart';
import 'package:network_monitor/services/realtime_service.dart';
import 'package:network_monitor/services/token_storage.dart';
import 'package:network_monitor/state/app_controller.dart';

Future<AppController> _seededController({
  required bool canSelfApprove,
  bool authenticated = true,
}) async {
  final storage = InMemoryTokenStorage(
    initialUrl: 'http://100.64.0.10:8080',
    initialSession: authenticated
        ? StoredSession(
            serverUrl: 'http://100.64.0.10:8080',
            accessToken: 'jwt',
            refreshToken: 'ref',
            user: UserProfile(
              id: 'u-1',
              username: canSelfApprove ? 'alice' : 'bob',
              role: 'User',
              canSelfApprove: canSelfApprove,
            ),
          )
        : null,
  );

  final mockClient = MockClient((req) async {
    switch (req.url.path) {
      case '/api/v1/auth/me':
        return http.Response(
          jsonEncode({
            'id': 'u-1',
            'username': canSelfApprove ? 'alice' : 'bob',
            'role': 'User',
            'canSelfApprove': canSelfApprove,
            'isActive': true,
          }),
          200,
        );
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
            {
              'id': 'd-1',
              'name': 'Alice Pixel 8',
              'lanIp': '192.0.2.42',
              'netBirdIp': '100.64.0.12',
              'osType': 'Android',
              'clientKind': 'MobileApp',
              'overrideMode': 'Strict',
              'isManagedAgent': false,
              'lastSeenUtc': DateTime.now().toUtc().toIso8601String(),
            },
          ]),
          200,
        );
      case '/api/v1/presets':
        return http.Response(
          jsonEncode([
            {
              'key': 'youtube',
              'displayName': 'YouTube',
              'category': 'Home',
              'description': 'Video streaming',
              'domains': ['youtube.com', 'googlevideo.com'],
            },
          ]),
          200,
        );
      case '/api/v1/rules':
        return http.Response(
          jsonEncode([
            {
              'id': 'r-global',
              'pattern': 'malware.test',
              'matchType': 'Wildcard',
              'action': 'Deny',
              'scope': 'GlobalHardBlock',
              'createdByUserId': 'admin-1',
              'canDelete': false,
              'isEnabled': true,
            },
            {
              'id': 'r-own',
              'pattern': 'docs.example.com',
              'matchType': 'Wildcard',
              'action': 'Allow',
              'scope': 'Device',
              'deviceId': 'd-1',
              'userId': 'u-1',
              'createdByUserId': 'u-1',
              'canDelete': true,
              'presetKey': 'youtube',
              'isEnabled': true,
            },
          ]),
          200,
        );
      case '/api/v1/traffic/recent':
        return http.Response(
          jsonEncode([
            {
              'id': 't-1',
              'timestampUtc': '2026-12-19T18:00:00Z',
              'clientIp': '192.0.2.42',
              'deviceId': 'd-1',
              'domain': 'ads.blocked.test',
              'queryType': 'A',
              'actionTaken': 'Deny',
              'reason': 'Default deny',
              'latencyMs': 1.8,
            },
          ]),
          200,
        );
      default:
        return http.Response('{}', 200);
    }
  });

  final api = ApiClient(
    tokenStorage: storage,
    httpClient: mockClient,
    initialBaseUrl: 'http://100.64.0.10:8080',
  );
  final controller = AppController(
    apiClient: api,
    realtimeService: RealtimeService(),
  );
  if (authenticated) {
    await controller.bootstrap();
  }
  return controller;
}

void main() {
  testWidgets('renders LoginScreen when unauthenticated', (tester) async {
    final controller = await _seededController(
      canSelfApprove: true,
      authenticated: false,
    );

    await tester.pumpWidget(
      NetworkMonitorApp(controller: controller, autoBootstrap: false),
    );
    await tester.pump();

    expect(find.text('NetworkMonitor'), findsOneWidget);
    expect(find.byKey(const Key('login_server_url')), findsOneWidget);
    expect(find.byKey(const Key('login_username')), findsOneWidget);
    expect(find.byKey(const Key('login_password')), findsOneWidget);
    expect(find.byKey(const Key('login_submit')), findsOneWidget);

    controller.dispose();
    controller.realtimeService.dispose();
  });

  testWidgets('phone (<720dp) uses BottomNavigationBar and Allow buttons',
      (tester) async {
    tester.view.physicalSize = const Size(390, 844);
    tester.view.devicePixelRatio = 1.0;
    addTearDown(tester.view.resetPhysicalSize);
    addTearDown(tester.view.resetDevicePixelRatio);

    final controller = await _seededController(canSelfApprove: true);
    await tester.pumpWidget(
      NetworkMonitorApp(controller: controller, autoBootstrap: false),
    );
    await tester.pumpAndSettle();

    expect(find.byKey(const Key('phone_bottom_nav')), findsOneWidget);
    expect(find.byKey(const Key('tablet_navigation_rail')), findsNothing);
    expect(find.text('ads.blocked.test'), findsOneWidget);
    expect(find.text('Allow 15m'), findsOneWidget);
    expect(find.text('Allow 1h'), findsOneWidget);
    expect(find.text('Forever'), findsOneWidget);
    expect(find.text('Deny'), findsOneWidget);

    controller.dispose();
    controller.realtimeService.dispose();
  });

  testWidgets(
      'tablet/iPad (>=720dp) uses NavigationRail + split-pane drawer and Request-Only UI',
      (tester) async {
    tester.view.physicalSize = const Size(1024, 768);
    tester.view.devicePixelRatio = 1.0;
    addTearDown(tester.view.resetPhysicalSize);
    addTearDown(tester.view.resetDevicePixelRatio);

    final controller = await _seededController(canSelfApprove: false);
    await tester.pumpWidget(
      NetworkMonitorApp(controller: controller, autoBootstrap: false),
    );
    await tester.pumpAndSettle();

    expect(find.byKey(const Key('tablet_navigation_rail')), findsOneWidget);
    expect(find.byKey(const Key('phone_bottom_nav')), findsNothing);
    expect(find.byKey(const Key('tablet_quick_action_drawer')), findsOneWidget);
    expect(find.text('Request Approval'), findsOneWidget);
    expect(find.text('Request Admin Approval'), findsOneWidget);
    expect(find.text('Allow 15m'), findsNothing);

    controller.dispose();
    controller.realtimeService.dispose();
  });

  testWidgets('Devices tab shows VPN/DNS Health Card and Rules tab shows presets',
      (tester) async {
    tester.view.physicalSize = const Size(390, 844);
    tester.view.devicePixelRatio = 1.0;
    addTearDown(tester.view.resetPhysicalSize);
    addTearDown(tester.view.resetDevicePixelRatio);

    final controller = await _seededController(canSelfApprove: true);
    await tester.pumpWidget(
      NetworkMonitorApp(controller: controller, autoBootstrap: false),
    );
    await tester.pumpAndSettle();

    // Navigate to Devices tab
    await tester.tap(find.text('Devices'));
    await tester.pumpAndSettle();
    expect(find.byKey(const Key('vpn_dns_health_card')), findsOneWidget);
    expect(find.text('VPN / DNS Protection Health'), findsOneWidget);
    expect(find.text('DNS Active (:53)'), findsOneWidget);
    expect(find.text('Alice Pixel 8'), findsOneWidget);

    // Navigate to Rules tab
    await tester.tap(find.text('Rules'));
    await tester.pumpAndSettle();
    expect(find.text('Service Presets'), findsOneWidget);
    expect(find.text('YouTube'), findsOneWidget);
    expect(find.text('docs.example.com'), findsOneWidget);
    expect(find.text('malware.test'), findsOneWidget);
    // Own rule has delete icon, GlobalHardBlock has lock icon
    expect(find.byIcon(Icons.delete_outline), findsOneWidget);
    expect(find.byIcon(Icons.lock_outline), findsOneWidget);

    controller.dispose();
    controller.realtimeService.dispose();
  });
}
