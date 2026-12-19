import 'package:material_ui/material_ui.dart';

import '../state/app_controller.dart';
import '../theme/noc_theme.dart';
import 'devices_screen.dart';
import 'live_feed_screen.dart';
import 'rules_screen.dart';
import 'settings_screen.dart';

/// Adaptive navigation shell:
/// - Phones (`width < 720dp`): [BottomNavigationBar]
/// - Tablets / iPads (`width >= 720dp`): persistent [NavigationRail] +
///   split-pane live feed & quick-action inspector drawer.
class HomeShell extends StatefulWidget {
  const HomeShell({super.key, required this.controller});

  static const double tabletBreakpoint = 720;

  final AppController controller;

  @override
  State<HomeShell> createState() => _HomeShellState();
}

class _HomeShellState extends State<HomeShell> {
  int _selectedIndex = 0;

  static const _titles = ['Live Feed', 'Devices', 'Rules & Presets', 'Settings'];

  @override
  Widget build(BuildContext context) {
    final c = widget.controller;

    return LayoutBuilder(
      builder: (context, constraints) {
        final isTablet = constraints.maxWidth >= HomeShell.tabletBreakpoint;

        final body = IndexedStack(
          index: _selectedIndex,
          children: [
            LiveFeedScreen(controller: c, isTabletSplit: isTablet),
            DevicesScreen(controller: c),
            RulesScreen(controller: c),
            SettingsScreen(controller: c),
          ],
        );

        final banner = _StatusBanner(controller: c);

        final appBar = AppBar(
          title: Row(
            children: [
              const Icon(Icons.shield_outlined, color: NocTheme.accent, size: 22),
              const SizedBox(width: 8),
              Flexible(
                child: Text(
                  _titles[_selectedIndex],
                  overflow: TextOverflow.ellipsis,
                  style: const TextStyle(
                    fontSize: 18,
                    fontWeight: FontWeight.w600,
                  ),
                ),
              ),
            ],
          ),
          actions: [
            _ModeBadge(mode: c.masterMode),
            const SizedBox(width: 6),
            _ConnectionDot(connected: c.wsConnected),
            IconButton(
              tooltip: 'Refresh',
              icon: const Icon(Icons.refresh),
              onPressed: c.refreshAll,
            ),
          ],
        );

        if (isTablet) {
          return Scaffold(
            appBar: appBar,
            body: Row(
              children: [
                NavigationRail(
                  key: const Key('tablet_navigation_rail'),
                  selectedIndex: _selectedIndex,
                  onDestinationSelected: (i) =>
                      setState(() => _selectedIndex = i),
                  labelType: NavigationRailLabelType.all,
                  destinations: const [
                    NavigationRailDestination(
                      icon: Icon(Icons.stream_outlined),
                      selectedIcon: Icon(Icons.stream),
                      label: Text('Live'),
                    ),
                    NavigationRailDestination(
                      icon: Icon(Icons.devices_outlined),
                      selectedIcon: Icon(Icons.devices),
                      label: Text('Devices'),
                    ),
                    NavigationRailDestination(
                      icon: Icon(Icons.rule_outlined),
                      selectedIcon: Icon(Icons.rule),
                      label: Text('Rules'),
                    ),
                    NavigationRailDestination(
                      icon: Icon(Icons.settings_outlined),
                      selectedIcon: Icon(Icons.settings),
                      label: Text('Settings'),
                    ),
                  ],
                ),
                const VerticalDivider(width: 1),
                Expanded(
                  child: Column(
                    children: [
                      banner,
                      Expanded(child: body),
                    ],
                  ),
                ),
              ],
            ),
          );
        }

        return Scaffold(
          appBar: appBar,
          body: Column(
            children: [
              banner,
              Expanded(child: body),
            ],
          ),
          bottomNavigationBar: BottomNavigationBar(
            key: const Key('phone_bottom_nav'),
            currentIndex: _selectedIndex,
            onTap: (i) => setState(() => _selectedIndex = i),
            items: const [
              BottomNavigationBarItem(
                icon: Icon(Icons.stream_outlined),
                activeIcon: Icon(Icons.stream),
                label: 'Live',
              ),
              BottomNavigationBarItem(
                icon: Icon(Icons.devices_outlined),
                activeIcon: Icon(Icons.devices),
                label: 'Devices',
              ),
              BottomNavigationBarItem(
                icon: Icon(Icons.rule_outlined),
                activeIcon: Icon(Icons.rule),
                label: 'Rules',
              ),
              BottomNavigationBarItem(
                icon: Icon(Icons.settings_outlined),
                activeIcon: Icon(Icons.settings),
                label: 'Settings',
              ),
            ],
          ),
        );
      },
    );
  }
}

class _ModeBadge extends StatelessWidget {
  const _ModeBadge({required this.mode});

  final String mode;

  @override
  Widget build(BuildContext context) {
    final color = switch (mode.toLowerCase()) {
      'lockdown' => NocTheme.deny,
      'monitoronly' => NocTheme.warn,
      _ => NocTheme.accent,
    };

    return Container(
      padding: const EdgeInsets.symmetric(horizontal: 8, vertical: 3),
      decoration: BoxDecoration(
        color: color.withValues(alpha: 0.14),
        borderRadius: BorderRadius.circular(999),
        border: Border.all(color: color.withValues(alpha: 0.45)),
      ),
      child: Text(
        mode,
        style: TextStyle(
          color: color,
          fontSize: 11,
          fontWeight: FontWeight.w600,
        ),
      ),
    );
  }
}

class _ConnectionDot extends StatelessWidget {
  const _ConnectionDot({required this.connected});

  final bool connected;

  @override
  Widget build(BuildContext context) {
    return Tooltip(
      message: connected ? 'Live stream connected' : 'Live stream offline',
      child: Padding(
        padding: const EdgeInsets.symmetric(horizontal: 6),
        child: Icon(
          Icons.circle,
          size: 10,
          color: connected ? NocTheme.allow : NocTheme.warn,
        ),
      ),
    );
  }
}

class _StatusBanner extends StatelessWidget {
  const _StatusBanner({required this.controller});

  final AppController controller;

  @override
  Widget build(BuildContext context) {
    final error = controller.errorMessage;
    final info = controller.statusMessage;
    if (error == null && info == null) return const SizedBox.shrink();

    final isError = error != null;
    final color = isError ? NocTheme.deny : NocTheme.allow;
    final text = error ?? info!;

    return Container(
      width: double.infinity,
      padding: const EdgeInsets.symmetric(horizontal: 12, vertical: 8),
      decoration: BoxDecoration(
        color: color.withValues(alpha: 0.14),
        border: Border(
          bottom: BorderSide(color: color.withValues(alpha: 0.35)),
        ),
      ),
      child: Row(
        children: [
          Icon(
            isError ? Icons.error_outline : Icons.check_circle_outline,
            size: 16,
            color: color,
          ),
          const SizedBox(width: 8),
          Expanded(
            child: Text(
              text,
              style: TextStyle(fontSize: 12, color: color),
            ),
          ),
          IconButton(
            constraints: const BoxConstraints(),
            padding: EdgeInsets.zero,
            icon: Icon(Icons.close, size: 16, color: color),
            onPressed: controller.clearStatus,
          ),
        ],
      ),
    );
  }
}
