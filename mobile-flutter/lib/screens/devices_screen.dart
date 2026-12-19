import 'package:material_ui/material_ui.dart';

import '../models/api_models.dart';
import '../state/app_controller.dart';
import '../theme/noc_theme.dart';

/// Displays the VPN/DNS Protection Health Card and the caller's devices.
class DevicesScreen extends StatelessWidget {
  const DevicesScreen({super.key, required this.controller});

  final AppController controller;

  @override
  Widget build(BuildContext context) {
    final devices = controller.devices;

    return ListView.builder(
      padding: const EdgeInsets.all(12),
      itemCount: devices.isEmpty ? 2 : devices.length + 1,
      itemBuilder: (context, index) {
        if (index == 0) {
          return Padding(
            padding: const EdgeInsets.only(bottom: 12),
            child: _ProtectionHealthCard(controller: controller),
          );
        }

        if (devices.isEmpty) {
          return const Card(
            child: Padding(
              padding: EdgeInsets.all(24),
              child: Column(
                children: [
                  Icon(
                    Icons.devices_other,
                    size: 36,
                    color: NocTheme.textMuted,
                  ),
                  SizedBox(height: 8),
                  Text('No devices assigned to your account yet.'),
                ],
              ),
            ),
          );
        }

        final device = devices[index - 1];
        return Padding(
          padding: const EdgeInsets.only(bottom: 8),
          child: _DeviceCard(device: device),
        );
      },
    );
  }
}

class _ProtectionHealthCard extends StatelessWidget {
  const _ProtectionHealthCard({required this.controller});

  final AppController controller;

  @override
  Widget build(BuildContext context) {
    final health = controller.health;
    final ok = health != null && health.isHealthy;
    final color = ok ? NocTheme.allow : NocTheme.deny;

    return Card(
      key: const Key('vpn_dns_health_card'),
      child: Padding(
        padding: const EdgeInsets.all(16),
        child: Column(
          crossAxisAlignment: CrossAxisAlignment.start,
          children: [
            Row(
              children: [
                Icon(
                  ok ? Icons.verified_user_outlined : Icons.gpp_bad_outlined,
                  color: color,
                ),
                const SizedBox(width: 8),
                const Expanded(
                  child: Text(
                    'VPN / DNS Protection Health',
                    style: TextStyle(fontSize: 15, fontWeight: FontWeight.w600),
                  ),
                ),
                IconButton(
                  tooltip: 'Re-check /api/v1/health',
                  onPressed: controller.isCheckingHealth
                      ? null
                      : () => controller.checkHealth(),
                  icon: controller.isCheckingHealth
                      ? const SizedBox(
                          width: 16,
                          height: 16,
                          child: CircularProgressIndicator(strokeWidth: 2),
                        )
                      : const Icon(Icons.refresh, size: 20),
                ),
              ],
            ),
            const SizedBox(height: 8),
            Text(
              ok
                  ? 'Connected to Gatekeeper over NetBird/LAN'
                  : (controller.healthError ??
                      'Unable to verify /api/v1/health'),
              style: TextStyle(fontSize: 13, color: color),
            ),
            const SizedBox(height: 10),
            if (ok)
              Wrap(
                spacing: 8,
                runSpacing: 8,
                children: [
                  _HealthPill(
                    label: 'Mode: ${health.masterMode}',
                    color: NocTheme.accent,
                  ),
                  _HealthPill(
                    label: health.dnsEnabled
                        ? 'DNS Active (:${health.dnsPort})'
                        : 'DNS Disabled',
                    color: health.dnsEnabled ? NocTheme.allow : NocTheme.warn,
                  ),
                  if (controller.healthLatencyMs != null)
                    _HealthPill(
                      label: '${controller.healthLatencyMs} ms',
                      color: NocTheme.textMuted,
                    ),
                ],
              ),
            const SizedBox(height: 8),
            Text(
              'Server: ${controller.serverUrl}',
              style: const TextStyle(fontSize: 11, color: NocTheme.textMuted),
            ),
          ],
        ),
      ),
    );
  }
}

class _HealthPill extends StatelessWidget {
  const _HealthPill({required this.label, required this.color});

  final String label;
  final Color color;

  @override
  Widget build(BuildContext context) {
    return Container(
      padding: const EdgeInsets.symmetric(horizontal: 8, vertical: 4),
      decoration: BoxDecoration(
        color: color.withValues(alpha: 0.14),
        borderRadius: BorderRadius.circular(8),
        border: Border.all(color: color.withValues(alpha: 0.4)),
      ),
      child: Text(
        label,
        style: TextStyle(
          fontSize: 11,
          fontWeight: FontWeight.w600,
          color: color,
        ),
      ),
    );
  }
}

class _DeviceCard extends StatelessWidget {
  const _DeviceCard({required this.device});

  final DeviceDto device;

  IconData _osIcon(OsType os) {
    return switch (os) {
      OsType.android => Icons.android,
      OsType.iOS => Icons.phone_iphone,
      OsType.macOS => Icons.laptop_mac,
      OsType.windows => Icons.desktop_windows,
      OsType.linux => Icons.dns_outlined,
      OsType.ioT => Icons.memory,
      OsType.unknown => Icons.devices_other,
    };
  }

  @override
  Widget build(BuildContext context) {
    final online = device.isOnline();
    final statusColor = online ? NocTheme.allow : NocTheme.textMuted;

    return Card(
      child: Padding(
        padding: const EdgeInsets.all(14),
        child: Column(
          crossAxisAlignment: CrossAxisAlignment.start,
          children: [
            Row(
              children: [
                Icon(_osIcon(device.osType), color: NocTheme.accent, size: 22),
                const SizedBox(width: 10),
                Expanded(
                  child: Column(
                    crossAxisAlignment: CrossAxisAlignment.start,
                    children: [
                      Text(
                        device.name,
                        style: const TextStyle(
                          fontSize: 15,
                          fontWeight: FontWeight.w600,
                        ),
                      ),
                      Text(
                        '${device.osType.apiValue} · ${device.clientKind.apiValue}',
                        style: const TextStyle(
                          fontSize: 11,
                          color: NocTheme.textMuted,
                        ),
                      ),
                    ],
                  ),
                ),
                Container(
                  padding: const EdgeInsets.symmetric(
                    horizontal: 8,
                    vertical: 3,
                  ),
                  decoration: BoxDecoration(
                    color: statusColor.withValues(alpha: 0.14),
                    borderRadius: BorderRadius.circular(999),
                  ),
                  child: Text(
                    online ? 'ONLINE' : 'OFFLINE',
                    style: TextStyle(
                      fontSize: 10,
                      fontWeight: FontWeight.w700,
                      color: statusColor,
                    ),
                  ),
                ),
              ],
            ),
            const SizedBox(height: 10),
            Wrap(
              spacing: 10,
              runSpacing: 6,
              children: [
                if (device.lanIp != null && device.lanIp!.isNotEmpty)
                  _HealthPill(
                    label: 'LAN: ${device.lanIp}',
                    color: NocTheme.textMuted,
                  ),
                if (device.netBirdIp != null && device.netBirdIp!.isNotEmpty)
                  _HealthPill(
                    label: 'NetBird: ${device.netBirdIp}',
                    color: NocTheme.accent,
                  ),
                _HealthPill(
                  label: 'Mode: ${device.overrideMode}',
                  color: device.overrideMode.toLowerCase() == 'blocked'
                      ? NocTheme.deny
                      : NocTheme.warn,
                ),
                if (device.isManagedAgent) ...[
                  _HealthPill(
                    label: device.firewallActive ? 'Firewall ON' : 'Firewall OFF',
                    color:
                        device.firewallActive ? NocTheme.allow : NocTheme.deny,
                  ),
                  _HealthPill(
                    label: device.dnsLocked ? 'DNS Locked' : 'DNS Unlocked',
                    color: device.dnsLocked ? NocTheme.allow : NocTheme.warn,
                  ),
                ],
              ],
            ),
          ],
        ),
      ),
    );
  }
}
