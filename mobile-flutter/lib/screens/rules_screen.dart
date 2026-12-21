import 'package:material_ui/material_ui.dart';

import '../models/api_models.dart';
import '../state/app_controller.dart';
import '../theme/noc_theme.dart';

/// Service Presets toggles, Add Rule dialog, and active DNS rules list.
class RulesScreen extends StatefulWidget {
  const RulesScreen({super.key, required this.controller});

  final AppController controller;

  @override
  State<RulesScreen> createState() => _RulesScreenState();
}

class _RulesScreenState extends State<RulesScreen> {
  String? _targetDeviceId;

  Future<void> _showAddRuleDialog() async {
    final patternCtrl = TextEditingController();
    final noteCtrl = TextEditingController();
    var matchType = DomainMatchType.wildcard;
    var action = RuleAction.allow;
    int? durationMinutes = 60;
    final c = widget.controller;

    bool? created;
    String? validationError;
    try {
      created = await showDialog<bool>(
        context: context,
        builder: (dialogContext) {
          return StatefulBuilder(
            builder: (ctx, setDialogState) {
              return AlertDialog(
                backgroundColor: NocTheme.surface,
                title: Text(
                  c.canSelfApprove ? 'Add DNS Rule' : 'Request / Add Rule',
                ),
                content: SingleChildScrollView(
                  child: Column(
                    mainAxisSize: MainAxisSize.min,
                    crossAxisAlignment: CrossAxisAlignment.stretch,
                    children: [
                      TextField(
                        key: const Key('add_rule_pattern'),
                        controller: patternCtrl,
                        autocorrect: false,
                        decoration: InputDecoration(
                          labelText: 'Domain pattern',
                          hintText: 'example.com',
                          errorText: validationError,
                        ),
                      ),
                      const SizedBox(height: 12),
                      DropdownButtonFormField<RuleAction>(
                        initialValue: action,
                        isExpanded: true,
                        decoration: const InputDecoration(labelText: 'Action'),
                        items: [
                          DropdownMenuItem(
                            value: RuleAction.allow,
                            child: Text(
                              c.canSelfApprove
                                  ? 'Allow'
                                  : 'Allow (Requests Admin approval)',
                              overflow: TextOverflow.ellipsis,
                            ),
                          ),
                          const DropdownMenuItem(
                            value: RuleAction.deny,
                            child: Text('Deny', overflow: TextOverflow.ellipsis),
                          ),
                        ],
                        onChanged: (v) {
                          if (v != null) setDialogState(() => action = v);
                        },
                      ),
                      const SizedBox(height: 12),
                      DropdownButtonFormField<DomainMatchType>(
                        initialValue: matchType,
                        isExpanded: true,
                        decoration: const InputDecoration(
                          labelText: 'Match Type',
                        ),
                        items: const [
                          DropdownMenuItem(
                            value: DomainMatchType.wildcard,
                            child: Text(
                              'Wildcard (incl. subdomains)',
                              overflow: TextOverflow.ellipsis,
                            ),
                          ),
                          DropdownMenuItem(
                            value: DomainMatchType.exact,
                            child: Text(
                              'Exact domain only',
                              overflow: TextOverflow.ellipsis,
                            ),
                          ),
                        ],
                        onChanged: (v) {
                          if (v != null) setDialogState(() => matchType = v);
                        },
                      ),
                      const SizedBox(height: 12),
                      DropdownButtonFormField<int?>(
                        initialValue: durationMinutes,
                        isExpanded: true,
                        decoration: const InputDecoration(labelText: 'Duration'),
                        items: const [
                          DropdownMenuItem(value: 15, child: Text('15 minutes')),
                          DropdownMenuItem(value: 60, child: Text('1 hour')),
                          DropdownMenuItem(value: 1440, child: Text('24 hours')),
                          DropdownMenuItem(value: null, child: Text('Forever')),
                        ],
                        onChanged: (v) =>
                            setDialogState(() => durationMinutes = v),
                      ),
                      const SizedBox(height: 12),
                      TextField(
                        controller: noteCtrl,
                        decoration: const InputDecoration(
                          labelText: 'Note (optional)',
                        ),
                      ),
                    ],
                  ),
                ),
                actions: [
                  TextButton(
                    onPressed: () => Navigator.of(dialogContext).pop(false),
                    child: const Text('Cancel'),
                  ),
                  FilledButton(
                    key: const Key('add_rule_submit'),
                    onPressed: () {
                      if (patternCtrl.text.trim().isEmpty) {
                        setDialogState(
                          () => validationError = 'Enter a domain pattern',
                        );
                        return;
                      }
                      Navigator.of(dialogContext).pop(true);
                    },
                    child: Text(
                      !c.canSelfApprove && action == RuleAction.allow
                          ? 'Request'
                          : 'Save',
                    ),
                  ),
                ],
              );
            },
          );
        },
      );

      if (created == true && patternCtrl.text.trim().isNotEmpty) {
        final effectiveDeviceId =
            c.devices.any((d) => d.id == _targetDeviceId)
                ? _targetDeviceId
                : null;
        final useDevice =
            effectiveDeviceId != null && effectiveDeviceId.isNotEmpty;
        await c.createRule(
          CreateRuleRequest(
            pattern: patternCtrl.text.trim(),
            matchType: matchType,
            action: action,
            scope: useDevice ? RuleScope.device : RuleScope.user,
            deviceId: useDevice ? effectiveDeviceId : null,
            durationMinutes: durationMinutes,
            note: noteCtrl.text.trim().isEmpty ? null : noteCtrl.text.trim(),
          ),
        );
      }
    } finally {
      patternCtrl.dispose();
      noteCtrl.dispose();
    }
  }

  @override
  Widget build(BuildContext context) {
    final c = widget.controller;
    final presets = c.presets;
    final rules = c.rules;
    final effectiveTargetDeviceId =
        c.devices.any((d) => d.id == _targetDeviceId) ? _targetDeviceId : null;

    return Stack(
      children: [
        ListView(
          padding: const EdgeInsets.fromLTRB(12, 12, 12, 88),
          children: [
            if (c.devices.isNotEmpty) ...[
              DropdownButtonFormField<String?>(
                key: ValueKey(effectiveTargetDeviceId),
                initialValue: effectiveTargetDeviceId,
                isExpanded: true,
                decoration: const InputDecoration(
                  labelText: 'Apply presets & new rules to',
                  prefixIcon: Icon(Icons.devices_outlined),
                ),
                items: [
                  const DropdownMenuItem<String?>(
                    value: null,
                    child: Text(
                      'All my devices (User scope)',
                      overflow: TextOverflow.ellipsis,
                    ),
                  ),
                  ...c.devices.map(
                    (d) => DropdownMenuItem<String?>(
                      value: d.id,
                      child: Text(
                        d.name,
                        overflow: TextOverflow.ellipsis,
                      ),
                    ),
                  ),
                ],
                onChanged: (v) => setState(() => _targetDeviceId = v),
              ),
              const SizedBox(height: 16),
            ],
            const Text(
              'Service Presets',
              style: TextStyle(fontSize: 15, fontWeight: FontWeight.w700),
            ),
            const SizedBox(height: 4),
            Text(
              c.canSelfApprove
                  ? 'Toggle common Home & Server services.'
                  : 'Your account requires Admin approval to enable presets.',
              style: const TextStyle(fontSize: 12, color: NocTheme.textMuted),
            ),
            const SizedBox(height: 8),
            if (presets.isEmpty)
              const Card(
                child: Padding(
                  padding: EdgeInsets.all(16),
                  child: Text(
                    'No presets loaded.',
                    style: TextStyle(color: NocTheme.textMuted),
                  ),
                ),
              )
            else
              ...presets.map(
                (preset) {
                  final enabled = c.isPresetEnabled(
                    preset.key,
                    deviceId: effectiveTargetDeviceId,
                  );
                  return Padding(
                    padding: const EdgeInsets.only(bottom: 8),
                    child: Card(
                      child: SwitchListTile(
                        value: enabled,
                        onChanged: c.canSelfApprove
                            ? (val) => c.togglePreset(
                                  key: preset.key,
                                  enabled: val,
                                  deviceId: effectiveTargetDeviceId,
                                )
                            : null,
                        title: Row(
                          children: [
                            Expanded(
                              child: Text(
                                preset.displayName,
                                style: const TextStyle(
                                  fontWeight: FontWeight.w600,
                                  fontSize: 14,
                                ),
                              ),
                            ),
                            Container(
                              padding: const EdgeInsets.symmetric(
                                horizontal: 6,
                                vertical: 2,
                              ),
                              decoration: BoxDecoration(
                                color: NocTheme.surfaceElevated,
                                borderRadius: BorderRadius.circular(6),
                              ),
                              child: Text(
                                preset.category,
                                style: const TextStyle(
                                  fontSize: 10,
                                  color: NocTheme.textMuted,
                                ),
                              ),
                            ),
                          ],
                        ),
                        subtitle: Text(
                          '${preset.description} (${preset.domains.length} domains)',
                          style: const TextStyle(
                            fontSize: 11,
                            color: NocTheme.textMuted,
                          ),
                        ),
                      ),
                    ),
                  );
                },
              ),
            const SizedBox(height: 16),
            Text(
              'Active Rules (${rules.length})',
              style: const TextStyle(fontSize: 15, fontWeight: FontWeight.w700),
            ),
            const SizedBox(height: 8),
            if (rules.isEmpty)
              const Card(
                child: Padding(
                  padding: EdgeInsets.all(16),
                  child: Text(
                    'No rules configured yet.',
                    style: TextStyle(color: NocTheme.textMuted),
                  ),
                ),
              )
            else
              ...rules.map((rule) {
                final isAllow = rule.action == RuleAction.allow;
                final color = isAllow ? NocTheme.allow : NocTheme.deny;
                final canDelete = rule.canBeDeletedBy(c.user);
                return Padding(
                  padding: const EdgeInsets.only(bottom: 8),
                  child: Card(
                    child: ListTile(
                      dense: true,
                      leading: Icon(
                        rule.scope.isGlobal
                            ? Icons.admin_panel_settings_outlined
                            : (isAllow ? Icons.check_circle_outline : Icons.block),
                        color: color,
                      ),
                      title: Text(
                        rule.pattern,
                        style: const TextStyle(
                          fontWeight: FontWeight.w600,
                          fontSize: 13,
                        ),
                      ),
                      subtitle: Text(
                        '${rule.action.apiValue} · ${rule.matchType.apiValue} · ${rule.scope.apiValue}'
                        '${rule.presetKey != null ? " · ${rule.presetKey}" : ""}',
                        style: const TextStyle(
                          fontSize: 11,
                          color: NocTheme.textMuted,
                        ),
                      ),
                      trailing: canDelete
                          ? IconButton(
                              tooltip: 'Delete rule',
                              icon: const Icon(
                                Icons.delete_outline,
                                color: NocTheme.deny,
                                size: 20,
                              ),
                              onPressed: () => c.deleteRule(rule.id),
                            )
                          : const Tooltip(
                              message: 'Managed by Admin',
                              child: Icon(
                                Icons.lock_outline,
                                size: 18,
                                color: NocTheme.textMuted,
                              ),
                            ),
                    ),
                  ),
                );
              }),
          ],
        ),
        Positioned(
          right: 16,
          bottom: 16,
          child: FloatingActionButton.extended(
            key: const Key('add_rule_fab'),
            onPressed: _showAddRuleDialog,
            backgroundColor: NocTheme.accent,
            foregroundColor: const Color(0xFF042F39),
            icon: const Icon(Icons.add),
            label: Text(c.canSelfApprove ? 'Add Rule' : 'Request Domain'),
          ),
        ),
      ],
    );
  }
}
