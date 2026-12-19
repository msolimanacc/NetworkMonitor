import 'package:material_ui/material_ui.dart';

import '../state/app_controller.dart';
import '../theme/noc_theme.dart';

/// Account profile, NetBird Always-on VPN setup checklist, and sign out.
class SettingsScreen extends StatelessWidget {
  const SettingsScreen({super.key, required this.controller});

  final AppController controller;

  @override
  Widget build(BuildContext context) {
    final user = controller.user;
    final canApprove = user?.canApproveDirectly ?? false;

    return ListView(
      padding: const EdgeInsets.all(12),
      children: [
        Card(
          child: Padding(
            padding: const EdgeInsets.all(16),
            child: Column(
              crossAxisAlignment: CrossAxisAlignment.start,
              children: [
                Row(
                  children: [
                    CircleAvatar(
                      backgroundColor: NocTheme.accent.withValues(alpha: 0.16),
                      foregroundColor: NocTheme.accent,
                      child: const Icon(Icons.person_outline),
                    ),
                    const SizedBox(width: 12),
                    Expanded(
                      child: Column(
                        crossAxisAlignment: CrossAxisAlignment.start,
                        children: [
                          Text(
                            user?.username ?? 'Unknown',
                            style: const TextStyle(
                              fontSize: 16,
                              fontWeight: FontWeight.w700,
                            ),
                          ),
                          Text(
                            'Role: ${user?.role ?? "User"}',
                            style: const TextStyle(
                              fontSize: 12,
                              color: NocTheme.textMuted,
                            ),
                          ),
                        ],
                      ),
                    ),
                  ],
                ),
                const SizedBox(height: 12),
                Container(
                  padding: const EdgeInsets.symmetric(
                    horizontal: 10,
                    vertical: 6,
                  ),
                  decoration: BoxDecoration(
                    color: (canApprove ? NocTheme.allow : NocTheme.warn)
                        .withValues(alpha: 0.14),
                    borderRadius: BorderRadius.circular(8),
                    border: Border.all(
                      color: (canApprove ? NocTheme.allow : NocTheme.warn)
                          .withValues(alpha: 0.4),
                    ),
                  ),
                  child: Row(
                    mainAxisSize: MainAxisSize.min,
                    children: [
                      Icon(
                        canApprove
                            ? Icons.verified_outlined
                            : Icons.approval_outlined,
                        size: 16,
                        color: canApprove ? NocTheme.allow : NocTheme.warn,
                      ),
                      const SizedBox(width: 6),
                      Flexible(
                        child: Text(
                          canApprove
                              ? 'Self-Approve Enabled (can allow domains directly)'
                              : 'Request-Only Account (Admin approval required)',
                          style: TextStyle(
                            fontSize: 12,
                            fontWeight: FontWeight.w600,
                            color: canApprove ? NocTheme.allow : NocTheme.warn,
                          ),
                        ),
                      ),
                    ],
                  ),
                ),
                const SizedBox(height: 10),
                Text(
                  'Server URL: ${controller.serverUrl}',
                  style: const TextStyle(
                    fontSize: 12,
                    color: NocTheme.textMuted,
                  ),
                ),
              ],
            ),
          ),
        ),
        const SizedBox(height: 12),
        Card(
          child: Padding(
            padding: const EdgeInsets.all(16),
            child: Column(
              crossAxisAlignment: CrossAxisAlignment.start,
              children: [
                const Row(
                  children: [
                    Icon(Icons.vpn_lock_outlined, color: NocTheme.accent),
                    SizedBox(width: 8),
                    Text(
                      'NetBird Always-on VPN Checklist',
                      style: TextStyle(
                        fontSize: 15,
                        fontWeight: FontWeight.w600,
                      ),
                    ),
                  ],
                ),
                const SizedBox(height: 10),
                const _ChecklistRow(
                  step: '1',
                  text:
                      'Install the official NetBird app from Google Play or the App Store.',
                ),
                const _ChecklistRow(
                  step: '2',
                  text:
                      'Connect to your NetBird management URL and verify this device gets a 100.x.y.z IP.',
                ),
                const _ChecklistRow(
                  step: '3',
                  text:
                      'Configure NetBird DNS nameserver to point at your NetworkMonitor server IP (port 53).',
                ),
                const _ChecklistRow(
                  step: '4',
                  text:
                      'Android: Enable Settings -> Network -> VPN -> NetBird -> Always-on VPN & Block connections without VPN.',
                ),
                const _ChecklistRow(
                  step: '5',
                  text:
                      'iOS/iPadOS: Enable Connect On Demand in Settings -> VPN -> NetBird (or MDM Always-on profile).',
                ),
                const SizedBox(height: 8),
                OutlinedButton.icon(
                  onPressed: () => controller.checkHealth(),
                  icon: const Icon(Icons.network_check, size: 18),
                  label: const Text('Verify Health Over NetBird'),
                ),
              ],
            ),
          ),
        ),
        const SizedBox(height: 16),
        OutlinedButton.icon(
          key: const Key('settings_sign_out'),
          style: OutlinedButton.styleFrom(
            foregroundColor: NocTheme.deny,
            side: BorderSide(color: NocTheme.deny.withValues(alpha: 0.5)),
            padding: const EdgeInsets.symmetric(vertical: 14),
          ),
          icon: const Icon(Icons.logout),
          label: const Text(
            'Sign Out',
            style: TextStyle(fontWeight: FontWeight.w600),
          ),
          onPressed: () => controller.logout(),
        ),
        const SizedBox(height: 16),
        const Text(
          'NetworkMonitor Mobile Control · v0.1.0\nZero telemetry · Zero Firebase · Android 7+ / iOS 13+',
          textAlign: TextAlign.center,
          style: TextStyle(fontSize: 11, color: NocTheme.textMuted),
        ),
      ],
    );
  }
}

class _ChecklistRow extends StatelessWidget {
  const _ChecklistRow({required this.step, required this.text});

  final String step;
  final String text;

  @override
  Widget build(BuildContext context) {
    return Padding(
      padding: const EdgeInsets.only(bottom: 8),
      child: Row(
        crossAxisAlignment: CrossAxisAlignment.start,
        children: [
          Container(
            width: 20,
            height: 20,
            alignment: Alignment.center,
            decoration: BoxDecoration(
              color: NocTheme.accent.withValues(alpha: 0.16),
              shape: BoxShape.circle,
            ),
            child: Text(
              step,
              style: const TextStyle(
                fontSize: 11,
                fontWeight: FontWeight.w700,
                color: NocTheme.accent,
              ),
            ),
          ),
          const SizedBox(width: 8),
          Expanded(
            child: Text(
              text,
              style: const TextStyle(fontSize: 12, color: NocTheme.textMuted),
            ),
          ),
        ],
      ),
    );
  }
}
