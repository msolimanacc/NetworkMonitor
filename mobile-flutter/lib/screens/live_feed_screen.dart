import 'package:material_ui/material_ui.dart';

import '../models/api_models.dart';
import '../state/app_controller.dart';
import '../theme/noc_theme.dart';

/// Real-time DNS traffic feed using [ListView.builder] over a capped 200-item
/// in-memory list for smooth performance on older phones and tablets.
class LiveFeedScreen extends StatelessWidget {
  const LiveFeedScreen({
    super.key,
    required this.controller,
    this.isTabletSplit = false,
  });

  final AppController controller;
  final bool isTabletSplit;

  @override
  Widget build(BuildContext context) {
    final items = controller.filteredFeed;

    final feedColumn = Column(
      children: [
        _FilterBar(controller: controller),
        Expanded(
          child: items.isEmpty
              ? const Center(
                  child: Padding(
                    padding: EdgeInsets.all(24),
                    child: Column(
                      mainAxisSize: MainAxisSize.min,
                      children: [
                        Icon(
                          Icons.radar_outlined,
                          size: 40,
                          color: NocTheme.textMuted,
                        ),
                        SizedBox(height: 10),
                        Text(
                          'Waiting for DNS queries...',
                          style: TextStyle(
                            fontSize: 15,
                            fontWeight: FontWeight.w500,
                          ),
                        ),
                        SizedBox(height: 4),
                        Text(
                          'Queries from your devices appear here in real time.',
                          textAlign: TextAlign.center,
                          style: TextStyle(
                            fontSize: 12,
                            color: NocTheme.textMuted,
                          ),
                        ),
                      ],
                    ),
                  ),
                )
              : ListView.builder(
                  itemCount: items.length,
                  padding: const EdgeInsets.fromLTRB(12, 6, 12, 16),
                  itemBuilder: (context, index) {
                    final item = items[index];
                    final selected = isTabletSplit &&
                        identical(controller.selectedFeedItem, item);
                    return Padding(
                      padding: const EdgeInsets.only(bottom: 8),
                      child: _FeedRow(
                        item: item,
                        deviceName: controller.deviceNameById(item.deviceId),
                        canSelfApprove: controller.canSelfApprove,
                        selected: selected,
                        onTap: isTabletSplit
                            ? () => controller.selectFeedItem(item)
                            : null,
                        onAllow: (minutes) => controller.allowDomain(
                          domain: item.domain,
                          deviceId: item.deviceId,
                          durationMinutes: minutes,
                        ),
                        onDeny: () => controller.denyDomain(
                          domain: item.domain,
                          deviceId: item.deviceId,
                        ),
                      ),
                    );
                  },
                ),
        ),
      ],
    );

    if (!isTabletSplit) {
      return feedColumn;
    }

    return Row(
      children: [
        Expanded(flex: 3, child: feedColumn),
        const VerticalDivider(width: 1),
        SizedBox(
          width: 310,
          child: _QuickActionDrawer(
            key: const Key('tablet_quick_action_drawer'),
            controller: controller,
            selected: controller.selectedFeedItem ??
                (items.isNotEmpty ? items.first : null),
          ),
        ),
      ],
    );
  }
}

class _FilterBar extends StatelessWidget {
  const _FilterBar({required this.controller});

  final AppController controller;

  @override
  Widget build(BuildContext context) {
    final filter = controller.feedFilter;
    return Container(
      padding: const EdgeInsets.fromLTRB(12, 10, 12, 8),
      decoration: const BoxDecoration(
        color: NocTheme.surface,
        border: Border(bottom: BorderSide(color: NocTheme.border)),
      ),
      child: Row(
        children: [
          Expanded(
            child: SingleChildScrollView(
              scrollDirection: Axis.horizontal,
              child: Row(
                children: [
                  _FilterChip(
                    label: 'All',
                    selected: filter == FeedFilter.all,
                    color: NocTheme.accent,
                    onTap: () => controller.setFeedFilter(FeedFilter.all),
                  ),
                  const SizedBox(width: 6),
                  _FilterChip(
                    label: 'Blocked',
                    selected: filter == FeedFilter.blocked,
                    color: NocTheme.deny,
                    onTap: () => controller.setFeedFilter(FeedFilter.blocked),
                  ),
                  const SizedBox(width: 6),
                  _FilterChip(
                    label: 'Allowed',
                    selected: filter == FeedFilter.allowed,
                    color: NocTheme.allow,
                    onTap: () => controller.setFeedFilter(FeedFilter.allowed),
                  ),
                ],
              ),
            ),
          ),
          const SizedBox(width: 8),
          Text(
            '${controller.feed.length}/${AppController.maxFeedItems}',
            style: const TextStyle(
              fontSize: 11,
              color: NocTheme.textMuted,
              fontFeatures: [FontFeature.tabularFigures()],
            ),
          ),
        ],
      ),
    );
  }
}

class _FilterChip extends StatelessWidget {
  const _FilterChip({
    required this.label,
    required this.selected,
    required this.color,
    required this.onTap,
  });

  final String label;
  final bool selected;
  final Color color;
  final VoidCallback onTap;

  @override
  Widget build(BuildContext context) {
    return ChoiceChip(
      label: Text(label),
      selected: selected,
      onSelected: (_) => onTap(),
      visualDensity: VisualDensity.compact,
      selectedColor: color.withValues(alpha: 0.2),
      labelStyle: TextStyle(
        fontSize: 12,
        fontWeight: selected ? FontWeight.w600 : FontWeight.w400,
        color: selected ? color : NocTheme.textMuted,
      ),
      side: BorderSide(
        color: selected ? color.withValues(alpha: 0.6) : NocTheme.border,
      ),
    );
  }
}

class _FeedRow extends StatelessWidget {
  const _FeedRow({
    required this.item,
    required this.deviceName,
    required this.canSelfApprove,
    required this.selected,
    required this.onAllow,
    required this.onDeny,
    this.onTap,
  });

  final TrafficLogDto item;
  final String? deviceName;
  final bool canSelfApprove;
  final bool selected;
  final VoidCallback? onTap;
  final void Function(int? durationMinutes) onAllow;
  final VoidCallback onDeny;

  @override
  Widget build(BuildContext context) {
    final color = item.isBlocked ? NocTheme.deny : NocTheme.allow;
    final t = item.timestampUtc.toLocal();
    final timeStr =
        '${t.hour.toString().padLeft(2, '0')}:${t.minute.toString().padLeft(2, '0')}:${t.second.toString().padLeft(2, '0')}';

    return InkWell(
      onTap: onTap,
      borderRadius: BorderRadius.circular(12),
      child: Container(
        padding: const EdgeInsets.all(12),
        decoration: BoxDecoration(
          color: selected ? NocTheme.surfaceElevated : NocTheme.surface,
          borderRadius: BorderRadius.circular(12),
          border: Border.all(
            color: selected ? NocTheme.accent : NocTheme.border,
          ),
        ),
        child: Column(
          crossAxisAlignment: CrossAxisAlignment.start,
          children: [
            Row(
              children: [
                Container(
                  width: 8,
                  height: 8,
                  decoration: BoxDecoration(
                    color: color,
                    shape: BoxShape.circle,
                  ),
                ),
                const SizedBox(width: 8),
                Expanded(
                  child: Text(
                    item.domain,
                    overflow: TextOverflow.ellipsis,
                    style: const TextStyle(
                      fontSize: 14,
                      fontWeight: FontWeight.w600,
                    ),
                  ),
                ),
                const SizedBox(width: 6),
                Container(
                  padding: const EdgeInsets.symmetric(horizontal: 6, vertical: 2),
                  decoration: BoxDecoration(
                    color: color.withValues(alpha: 0.14),
                    borderRadius: BorderRadius.circular(6),
                  ),
                  child: Text(
                    item.isBlocked ? 'BLOCKED' : 'ALLOWED',
                    style: TextStyle(
                      fontSize: 10,
                      fontWeight: FontWeight.w700,
                      color: color,
                    ),
                  ),
                ),
              ],
            ),
            const SizedBox(height: 6),
            Wrap(
              spacing: 10,
              runSpacing: 2,
              children: [
                Text(
                  timeStr,
                  style: const TextStyle(fontSize: 11, color: NocTheme.textMuted),
                ),
                if (deviceName != null)
                  Text(
                    deviceName!,
                    style: const TextStyle(fontSize: 11, color: NocTheme.accent),
                  )
                else if (item.clientIp.isNotEmpty)
                  Text(
                    item.clientIp,
                    style: const TextStyle(
                      fontSize: 11,
                      color: NocTheme.textMuted,
                    ),
                  ),
                Text(
                  item.queryType,
                  style: const TextStyle(fontSize: 11, color: NocTheme.textMuted),
                ),
                if (item.latencyMs > 0)
                  Text(
                    '${item.latencyMs.toStringAsFixed(0)} ms',
                    style: const TextStyle(
                      fontSize: 11,
                      color: NocTheme.textMuted,
                    ),
                  ),
              ],
            ),
            if (item.reason != null && item.reason!.isNotEmpty) ...[
              const SizedBox(height: 4),
              Text(
                item.reason!,
                style: const TextStyle(fontSize: 11, color: NocTheme.textMuted),
              ),
            ],
            const SizedBox(height: 8),
            Wrap(
              spacing: 6,
              runSpacing: 6,
              children: canSelfApprove
                  ? [
                      _ActionPill(
                        label: 'Allow 15m',
                        color: NocTheme.allow,
                        onPressed: () => onAllow(15),
                      ),
                      _ActionPill(
                        label: 'Allow 1h',
                        color: NocTheme.allow,
                        onPressed: () => onAllow(60),
                      ),
                      _ActionPill(
                        label: 'Forever',
                        color: NocTheme.accent,
                        onPressed: () => onAllow(null),
                      ),
                      _ActionPill(
                        label: 'Deny',
                        color: NocTheme.deny,
                        onPressed: onDeny,
                      ),
                    ]
                  : [
                      _ActionPill(
                        label: 'Request Approval',
                        color: NocTheme.warn,
                        onPressed: () => onAllow(60),
                      ),
                      _ActionPill(
                        label: 'Deny',
                        color: NocTheme.deny,
                        onPressed: onDeny,
                      ),
                    ],
            ),
          ],
        ),
      ),
    );
  }
}

class _ActionPill extends StatelessWidget {
  const _ActionPill({
    required this.label,
    required this.color,
    required this.onPressed,
  });

  final String label;
  final Color color;
  final VoidCallback onPressed;

  @override
  Widget build(BuildContext context) {
    return OutlinedButton(
      onPressed: onPressed,
      style: OutlinedButton.styleFrom(
        foregroundColor: color,
        side: BorderSide(color: color.withValues(alpha: 0.45)),
        padding: const EdgeInsets.symmetric(horizontal: 10, vertical: 4),
        minimumSize: const Size(0, 30),
        tapTargetSize: MaterialTapTargetSize.shrinkWrap,
        textStyle: const TextStyle(fontSize: 11, fontWeight: FontWeight.w600),
      ),
      child: Text(label),
    );
  }
}

class _QuickActionDrawer extends StatelessWidget {
  const _QuickActionDrawer({
    super.key,
    required this.controller,
    required this.selected,
  });

  final AppController controller;
  final TrafficLogDto? selected;

  @override
  Widget build(BuildContext context) {
    final item = selected;
    if (item == null) {
      return const Center(
        child: Padding(
          padding: EdgeInsets.all(20),
          child: Text(
            'Select a DNS query to inspect and apply quick rules.',
            textAlign: TextAlign.center,
            style: TextStyle(color: NocTheme.textMuted, fontSize: 13),
          ),
        ),
      );
    }

    final deviceName = controller.deviceNameById(item.deviceId) ?? item.clientIp;
    final canApprove = controller.canSelfApprove;

    return Padding(
      padding: const EdgeInsets.all(16),
      child: Column(
        crossAxisAlignment: CrossAxisAlignment.stretch,
        children: [
          const Text(
            'Quick Action',
            style: TextStyle(
              fontSize: 13,
              fontWeight: FontWeight.w600,
              color: NocTheme.textMuted,
            ),
          ),
          const SizedBox(height: 8),
          Text(
            item.domain,
            style: const TextStyle(fontSize: 16, fontWeight: FontWeight.w700),
          ),
          const SizedBox(height: 12),
          _DetailLine(label: 'Device / IP', value: deviceName),
          _DetailLine(label: 'Query Type', value: item.queryType),
          _DetailLine(
            label: 'Status',
            value: item.isBlocked ? 'Blocked' : 'Allowed',
          ),
          _DetailLine(
            label: 'Latency',
            value: '${item.latencyMs.toStringAsFixed(1)} ms',
          ),
          if (item.reason != null && item.reason!.isNotEmpty)
            _DetailLine(label: 'Reason', value: item.reason!),
          const SizedBox(height: 18),
          if (canApprove) ...[
            FilledButton.icon(
              icon: const Icon(Icons.timer_outlined, size: 16),
              label: const Text('Allow 15 minutes'),
              onPressed: () => controller.allowDomain(
                domain: item.domain,
                deviceId: item.deviceId,
                durationMinutes: 15,
              ),
            ),
            const SizedBox(height: 8),
            FilledButton.tonalIcon(
              icon: const Icon(Icons.schedule, size: 16),
              label: const Text('Allow 1 hour'),
              onPressed: () => controller.allowDomain(
                domain: item.domain,
                deviceId: item.deviceId,
                durationMinutes: 60,
              ),
            ),
            const SizedBox(height: 8),
            OutlinedButton.icon(
              icon: const Icon(Icons.all_inclusive, size: 16),
              label: const Text('Allow Forever'),
              onPressed: () => controller.allowDomain(
                domain: item.domain,
                deviceId: item.deviceId,
              ),
            ),
          ] else ...[
            FilledButton.icon(
              icon: const Icon(Icons.approval_outlined, size: 16),
              style: FilledButton.styleFrom(
                backgroundColor: NocTheme.warn,
                foregroundColor: Colors.black,
              ),
              label: const Text('Request Admin Approval'),
              onPressed: () => controller.allowDomain(
                domain: item.domain,
                deviceId: item.deviceId,
                durationMinutes: 60,
              ),
            ),
            const SizedBox(height: 6),
            const Text(
              'Your account requires Admin approval to allow domains.',
              style: TextStyle(fontSize: 11, color: NocTheme.textMuted),
            ),
          ],
          const SizedBox(height: 8),
          OutlinedButton.icon(
            icon: const Icon(Icons.block, size: 16, color: NocTheme.deny),
            style: OutlinedButton.styleFrom(foregroundColor: NocTheme.deny),
            label: const Text('Deny Domain'),
            onPressed: () => controller.denyDomain(
              domain: item.domain,
              deviceId: item.deviceId,
            ),
          ),
        ],
      ),
    );
  }
}

class _DetailLine extends StatelessWidget {
  const _DetailLine({required this.label, required this.value});

  final String label;
  final String value;

  @override
  Widget build(BuildContext context) {
    return Padding(
      padding: const EdgeInsets.only(bottom: 6),
      child: Row(
        crossAxisAlignment: CrossAxisAlignment.start,
        children: [
          SizedBox(
            width: 88,
            child: Text(
              label,
              style: const TextStyle(fontSize: 12, color: NocTheme.textMuted),
            ),
          ),
          Expanded(
            child: Text(
              value,
              style: const TextStyle(fontSize: 12, fontWeight: FontWeight.w500),
            ),
          ),
        ],
      ),
    );
  }
}
