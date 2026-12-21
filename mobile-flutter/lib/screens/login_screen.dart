import 'package:material_ui/material_ui.dart';

import '../state/app_controller.dart';
import '../theme/noc_theme.dart';

/// Server URL + username/password sign-in screen.
class LoginScreen extends StatefulWidget {
  const LoginScreen({super.key, required this.controller});

  final AppController controller;

  @override
  State<LoginScreen> createState() => _LoginScreenState();
}

class _LoginScreenState extends State<LoginScreen> {
  final _formKey = GlobalKey<FormState>();
  late final TextEditingController _serverController;
  final _usernameController = TextEditingController();
  final _passwordController = TextEditingController();
  final _deviceNameController = TextEditingController();
  bool _obscurePassword = true;
  bool? _pingOk;
  String? _pingMessage;
  bool _pinging = false;

  @override
  void initState() {
    super.initState();
    _serverController = TextEditingController(text: widget.controller.serverUrl);
  }

  @override
  void dispose() {
    _serverController.dispose();
    _usernameController.dispose();
    _passwordController.dispose();
    _deviceNameController.dispose();
    super.dispose();
  }

  Future<void> _testServer() async {
    final url = _serverController.text.trim();
    if (url.isEmpty) return;
    setState(() {
      _pinging = true;
      _pingMessage = null;
      _pingOk = null;
    });
    try {
      final h = await widget.controller.apiClient.getHealth(
        serverUrlOverride: url,
      );
      if (!mounted) return;
      setState(() {
        _pinging = false;
        _pingOk = h.isHealthy;
        _pingMessage = h.isHealthy
            ? 'Connected · ${h.masterMode} · DNS ${h.dnsEnabled ? "ON (${h.dnsPort})" : "OFF"}'
            : 'Server reported status: ${h.status}';
      });
    } on Exception catch (e) {
      if (!mounted) return;
      setState(() {
        _pinging = false;
        _pingOk = false;
        _pingMessage = e.toString().replaceFirst('Exception: ', '');
      });
    }
  }

  Future<void> _submit() async {
    if (!_formKey.currentState!.validate()) return;
    await widget.controller.login(
      serverUrl: _serverController.text.trim(),
      username: _usernameController.text.trim(),
      password: _passwordController.text,
      deviceName: _deviceNameController.text.trim().isEmpty
          ? null
          : _deviceNameController.text.trim(),
    );
  }

  @override
  Widget build(BuildContext context) {
    return Scaffold(
      body: SafeArea(
        child: Center(
          child: SingleChildScrollView(
            padding: const EdgeInsets.all(24),
            child: ConstrainedBox(
              constraints: const BoxConstraints(maxWidth: 420),
              child: Card(
                child: Padding(
                  padding: const EdgeInsets.all(24),
                  child: Form(
                    key: _formKey,
                    child: Column(
                      mainAxisSize: MainAxisSize.min,
                      crossAxisAlignment: CrossAxisAlignment.stretch,
                      children: [
                        Row(
                          children: [
                            Container(
                              width: 44,
                              height: 44,
                              decoration: BoxDecoration(
                                color: NocTheme.accent.withValues(alpha: 0.16),
                                borderRadius: BorderRadius.circular(12),
                              ),
                              child: const Icon(
                                Icons.shield_outlined,
                                color: NocTheme.accent,
                                size: 26,
                              ),
                            ),
                            const SizedBox(width: 12),
                            const Expanded(
                              child: Column(
                                crossAxisAlignment: CrossAxisAlignment.start,
                                children: [
                                  Text(
                                    'NetworkMonitor',
                                    style: TextStyle(
                                      fontSize: 20,
                                      fontWeight: FontWeight.w700,
                                    ),
                                  ),
                                  Text(
                                    'DNS Gatekeeper Control',
                                    style: TextStyle(
                                      fontSize: 12,
                                      color: NocTheme.textMuted,
                                    ),
                                  ),
                                ],
                              ),
                            ),
                          ],
                        ),
                        const SizedBox(height: 24),
                        TextFormField(
                          key: const Key('login_server_url'),
                          controller: _serverController,
                          keyboardType: TextInputType.url,
                          autocorrect: false,
                          decoration: InputDecoration(
                            labelText: 'Server URL (LAN or NetBird)',
                            hintText: 'https://netmon.example.com',
                            prefixIcon: const Icon(Icons.dns_outlined),
                            suffixIcon: IconButton(
                              tooltip: 'Check server health',
                              onPressed: _pinging ? null : _testServer,
                              icon: _pinging
                                  ? const SizedBox(
                                      width: 16,
                                      height: 16,
                                      child: CircularProgressIndicator(
                                        strokeWidth: 2,
                                      ),
                                    )
                                  : const Icon(Icons.network_check),
                            ),
                          ),
                          validator: (v) {
                            if (v == null || v.trim().isEmpty) {
                              return 'Enter the server URL';
                            }
                            return null;
                          },
                        ),
                        if (_pingMessage != null) ...[
                          const SizedBox(height: 8),
                          Text(
                            _pingMessage!,
                            style: TextStyle(
                              fontSize: 12,
                              color: _pingOk == true
                                  ? NocTheme.allow
                                  : NocTheme.deny,
                            ),
                          ),
                        ],
                        const SizedBox(height: 14),
                        TextFormField(
                          key: const Key('login_username'),
                          controller: _usernameController,
                          autocorrect: false,
                          textInputAction: TextInputAction.next,
                          decoration: const InputDecoration(
                            labelText: 'Username',
                            prefixIcon: Icon(Icons.person_outline),
                          ),
                          validator: (v) {
                            if (v == null || v.trim().isEmpty) {
                              return 'Enter your username';
                            }
                            return null;
                          },
                        ),
                        const SizedBox(height: 14),
                        TextFormField(
                          key: const Key('login_password'),
                          controller: _passwordController,
                          obscureText: _obscurePassword,
                          autocorrect: false,
                          enableSuggestions: false,
                          textInputAction: TextInputAction.next,
                          decoration: InputDecoration(
                            labelText: 'Password',
                            prefixIcon: const Icon(Icons.lock_outline),
                            suffixIcon: IconButton(
                              icon: Icon(
                                _obscurePassword
                                    ? Icons.visibility_outlined
                                    : Icons.visibility_off_outlined,
                              ),
                              onPressed: () => setState(
                                () => _obscurePassword = !_obscurePassword,
                              ),
                            ),
                          ),
                          validator: (v) {
                            if (v == null || v.isEmpty) {
                              return 'Enter your password';
                            }
                            return null;
                          },
                        ),
                        const SizedBox(height: 14),
                        TextFormField(
                          key: const Key('login_device_name'),
                          controller: _deviceNameController,
                          textInputAction: TextInputAction.done,
                          onFieldSubmitted: (_) => _submit(),
                          decoration: const InputDecoration(
                            labelText: 'Device label (optional)',
                            hintText: 'e.g. Pixel 8 or iPad Air',
                            prefixIcon: Icon(Icons.smartphone_outlined),
                          ),
                        ),
                        if (widget.controller.errorMessage != null) ...[
                          const SizedBox(height: 14),
                          Container(
                            padding: const EdgeInsets.all(10),
                            decoration: BoxDecoration(
                              color: NocTheme.deny.withValues(alpha: 0.14),
                              borderRadius: BorderRadius.circular(8),
                              border: Border.all(
                                color: NocTheme.deny.withValues(alpha: 0.4),
                              ),
                            ),
                            child: Text(
                              widget.controller.errorMessage!,
                              style: const TextStyle(
                                color: NocTheme.deny,
                                fontSize: 13,
                              ),
                            ),
                          ),
                        ],
                        const SizedBox(height: 20),
                        FilledButton(
                          key: const Key('login_submit'),
                          onPressed:
                              widget.controller.isLoading ? null : _submit,
                          style: FilledButton.styleFrom(
                            padding: const EdgeInsets.symmetric(vertical: 14),
                          ),
                          child: widget.controller.isLoading
                              ? const SizedBox(
                                  width: 20,
                                  height: 20,
                                  child: CircularProgressIndicator(
                                    strokeWidth: 2,
                                  ),
                                )
                              : const Text(
                                  'Sign In',
                                  style: TextStyle(fontWeight: FontWeight.w600),
                                ),
                        ),
                        const SizedBox(height: 12),
                        const Text(
                          'Keep the official NetBird VPN app enabled when away from home.',
                          textAlign: TextAlign.center,
                          style: TextStyle(
                            fontSize: 11,
                            color: NocTheme.textMuted,
                          ),
                        ),
                      ],
                    ),
                  ),
                ),
              ),
            ),
          ),
        ),
      ),
    );
  }
}
