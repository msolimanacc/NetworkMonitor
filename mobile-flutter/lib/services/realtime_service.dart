import 'dart:async';
import 'dart:convert';
import 'dart:math' as math;

import 'package:web_socket_channel/io.dart';
import 'package:web_socket_channel/web_socket_channel.dart';

import '../models/api_models.dart';

typedef WebSocketChannelFactory = WebSocketChannel Function(
  Uri uri, {
  Map<String, dynamic>? headers,
});

/// Manages the real-time `/ws/events` WebSocket connection using header-based
/// bearer authentication (never placing JWTs in URL query strings).
class RealtimeService {
  RealtimeService({
    WebSocketChannelFactory? channelFactory,
    this.baseBackoff = const Duration(seconds: 1),
    this.maxBackoff = const Duration(seconds: 30),
    math.Random? random,
  })  : _channelFactory = channelFactory ?? _defaultChannelFactory,
        _random = random ?? math.Random();

  static WebSocketChannel _defaultChannelFactory(
    Uri uri, {
    Map<String, dynamic>? headers,
  }) =>
      IOWebSocketChannel.connect(uri, headers: headers);

  final WebSocketChannelFactory _channelFactory;
  final Duration baseBackoff;
  final Duration maxBackoff;
  final math.Random _random;

  final _eventsController = StreamController<WsEnvelope>.broadcast();
  final _connectedController = StreamController<bool>.broadcast();

  WebSocketChannel? _channel;
  // ignore: cancel_subscriptions
  StreamSubscription<dynamic>? _subscription; // Cancelled in _closeSocket() called by disconnect()/dispose().
  Timer? _reconnectTimer;

  String? _serverUrl;
  String? _accessToken;
  bool _disposed = false;
  bool _paused = false;
  bool _shouldReconnect = false;
  bool _connected = false;
  int _attempt = 0;
  int _socketGen = 0;

  Stream<WsEnvelope> get events => _eventsController.stream;
  Stream<bool> get connectionState => _connectedController.stream;
  bool get isConnected => _connected;
  bool get isPaused => _paused;

  /// Converts an HTTP(S) server base URL into a WS(S) `/ws/events` URI without credentials, query, or fragment.
  static Uri buildEventsUri(String serverUrl) {
    final trimmed = serverUrl.trim().replaceAll(RegExp(r'/+$'), '');
    final base = Uri.parse(trimmed);
    final scheme = base.scheme == 'https' ? 'wss' : 'ws';
    final pathPrefix = base.path.replaceAll(RegExp(r'/+$'), '');
    return Uri(
      scheme: scheme,
      host: base.host,
      port: base.hasPort ? base.port : null,
      path: '$pathPrefix/ws/events',
    );
  }

  /// Starts listening for real-time events.
  void connect({required String serverUrl, required String accessToken}) {
    if (_disposed) return;
    _serverUrl = serverUrl;
    _accessToken = accessToken;
    _shouldReconnect = true;
    _attempt = 0;
    _reconnectTimer?.cancel();
    if (!_paused) {
      _openSocket();
    }
  }

  /// Updates the bearer token used for subsequent reconnects, and immediately
  /// resets backoff/reconnects if the socket is currently disconnected.
  void updateToken(String accessToken) {
    if (_disposed || accessToken.isEmpty) return;
    _accessToken = accessToken;
    _attempt = 0;
    if (_shouldReconnect && !_paused && !_connected && _serverUrl != null) {
      _reconnectTimer?.cancel();
      _openSocket();
    }
  }

  /// Pauses reconnect loops and closes the active socket while backgrounded.
  void pause() {
    if (_paused) return;
    _paused = true;
    _reconnectTimer?.cancel();
    _closeSocket();
  }

  /// Resumes the WebSocket connection when returning to the foreground.
  void resume() {
    if (!_paused || _disposed) return;
    _paused = false;
    if (_shouldReconnect && _serverUrl != null && _accessToken != null) {
      _attempt = 0;
      _openSocket();
    }
  }

  /// Permanently disconnects until [connect] is called again.
  void disconnect() {
    _shouldReconnect = false;
    _reconnectTimer?.cancel();
    _attempt = 0;
    _serverUrl = null;
    _accessToken = null;
    _closeSocket();
  }

  void _openSocket() {
    _closeSocket();
    final serverUrl = _serverUrl;
    final token = _accessToken;
    if (_disposed || _paused || !_shouldReconnect) return;
    if (serverUrl == null ||
        serverUrl.isEmpty ||
        token == null ||
        token.isEmpty) {
      return;
    }

    final gen = ++_socketGen;
    try {
      final uri = buildEventsUri(serverUrl);
      final channel = _channelFactory(
        uri,
        headers: {'Authorization': 'Bearer $token'},
      );
      _channel = channel;

      _subscription = channel.stream.listen(
        (raw) {
          if (gen != _socketGen) return;
          if (!_connected) {
            _setConnected(true);
            _attempt = 0;
          }
          _handleMessage(raw);
        },
        onError: (_) {
          if (gen != _socketGen) return;
          _socketGen++;
          _setConnected(false);
          _scheduleReconnect();
        },
        onDone: () {
          if (gen != _socketGen) return;
          _socketGen++;
          _setConnected(false);
          _scheduleReconnect();
        },
        cancelOnError: true,
      );

      // Wait for handshake completion before marking connected
      unawaited(
        channel.ready.then(
          (_) {
            if (gen == _socketGen && !_disposed && !_paused && _shouldReconnect) {
              _setConnected(true);
              _attempt = 0;
            }
          },
          onError: (_) {
            if (gen == _socketGen) {
              _socketGen++;
              _setConnected(false);
              _scheduleReconnect();
            }
          },
        ),
      );
    } catch (_) {
      _setConnected(false);
      _scheduleReconnect();
    }
  }

  void _handleMessage(dynamic raw) {
    try {
      final text = raw is String ? raw : utf8.decode(raw as List<int>);
      final decoded = jsonDecode(text);
      if (decoded is Map<String, dynamic>) {
        final env = WsEnvelope.fromJson(decoded);
        if (env.type.isNotEmpty && !_eventsController.isClosed) {
          _eventsController.add(env);
        }
      }
    } catch (_) {
      // Ignore malformed frames without tearing down the stream.
    }
  }

  void _scheduleReconnect() {
    if (_disposed || _paused || !_shouldReconnect) return;
    _reconnectTimer?.cancel();

    final multiplier = math.pow(2, math.min(_attempt, 6)).toInt();
    final baseMs = math.min(
      baseBackoff.inMilliseconds * multiplier,
      maxBackoff.inMilliseconds,
    );
    // ±25% randomized jitter to avoid reconnect storms
    final jitterFactor = 0.75 + (_random.nextDouble() * 0.5);
    final delayMs = math.max(100, (baseMs * jitterFactor).round());
    _attempt++;

    _reconnectTimer = Timer(Duration(milliseconds: delayMs), () {
      if (!_disposed && !_paused && _shouldReconnect) {
        _openSocket();
      }
    });
  }

  void _closeSocket() {
    _socketGen++;
    final sub = _subscription;
    _subscription = null;
    if (sub != null) {
      unawaited(sub.cancel());
    }
    final channel = _channel;
    _channel = null;
    if (channel != null) {
      unawaited(channel.sink.close().catchError((_) {}));
    }
    _setConnected(false);
  }

  void _setConnected(bool value) {
    if (_connected == value) return;
    _connected = value;
    if (!_connectedController.isClosed) {
      _connectedController.add(value);
    }
  }

  void dispose() {
    _disposed = true;
    disconnect();
    unawaited(_eventsController.close());
    unawaited(_connectedController.close());
  }
}
