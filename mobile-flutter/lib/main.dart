import 'dart:async';

import 'package:material_ui/material_ui.dart';

import 'screens/home_shell.dart';
import 'screens/login_screen.dart';
import 'services/api_client.dart';
import 'services/realtime_service.dart';
import 'services/token_storage.dart';
import 'state/app_controller.dart';
import 'theme/noc_theme.dart';

void main() {
  WidgetsFlutterBinding.ensureInitialized();

  final storage = SecureTokenStorage();
  final realtime = RealtimeService();
  late final AppController controller;
  final api = ApiClient(
    tokenStorage: storage,
    onSessionExpired: () => controller.handleSessionExpired(),
    onTokenRefreshed: realtime.updateToken,
  );
  controller = AppController(apiClient: api, realtimeService: realtime);

  runApp(NetworkMonitorApp(controller: controller));
}

/// Root widget with Material 3 dark NOC theme and lifecycle observer that
/// pauses WebSocket reconnect polling while the app is backgrounded.
class NetworkMonitorApp extends StatefulWidget {
  const NetworkMonitorApp({
    super.key,
    required this.controller,
    this.autoBootstrap = true,
  });

  final AppController controller;
  final bool autoBootstrap;

  @override
  State<NetworkMonitorApp> createState() => _NetworkMonitorAppState();
}

class _NetworkMonitorAppState extends State<NetworkMonitorApp>
    with WidgetsBindingObserver {
  @override
  void initState() {
    super.initState();
    WidgetsBinding.instance.addObserver(this);
    if (widget.autoBootstrap) {
      unawaited(widget.controller.bootstrap());
    }
  }

  @override
  void didChangeAppLifecycleState(AppLifecycleState state) {
    switch (state) {
      case AppLifecycleState.paused:
      case AppLifecycleState.hidden:
      case AppLifecycleState.detached:
        widget.controller.setAppPaused(true);
      case AppLifecycleState.resumed:
        widget.controller.setAppPaused(false);
      case AppLifecycleState.inactive:
        break;
    }
  }

  @override
  void dispose() {
    WidgetsBinding.instance.removeObserver(this);
    super.dispose();
  }

  @override
  Widget build(BuildContext context) {
    return MaterialApp(
      title: 'NetworkMonitor',
      debugShowCheckedModeBanner: false,
      theme: NocTheme.dark(),
      home: ListenableBuilder(
        listenable: widget.controller,
        builder: (context, _) {
          if (!widget.controller.isInitialized && widget.autoBootstrap) {
            return const Scaffold(
              body: Center(
                child: Column(
                  mainAxisSize: MainAxisSize.min,
                  children: [
                    Icon(
                      Icons.shield_outlined,
                      color: NocTheme.accent,
                      size: 40,
                    ),
                    SizedBox(height: 16),
                    CircularProgressIndicator(strokeWidth: 2),
                  ],
                ),
              ),
            );
          }

          if (!widget.controller.isAuthenticated) {
            return LoginScreen(controller: widget.controller);
          }

          return HomeShell(controller: widget.controller);
        },
      ),
    );
  }
}
