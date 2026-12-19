import 'dart:async';
import 'dart:convert';
import 'dart:math' as math;

import 'package:web_socket_channel/web_socket_channel.dart';

import '../models/api_models.dart';

typedef WebSocketChannelFactory = WebSocketChannel Function(Uri uri);

/// Manages the real-time `/ws/events?access_token=...` WebSocket connection.
///
/// Features exponential backoff reconnects and [pause]/[resume] hooks so the
/// app stops polling while backgrounded on older phones and tablets.
class RealtimeService {
  RealtimeService({
    WebSocketChannelFactory? channelFactory,
    this.baseBackoff = const Duration(seconds: 1),
    this.maxBackoff = const Duration(seconds: 30),
  }) : _channelFactory = channelFactory ?? WebSocketChannel.connect;

  final WebSocketChannelFactory _channelFactory;
  final Duration baseBackoff;
  final Duration maxBackoff;

  final _eventsController = StreamController<WsEnvelope>.broadcast();
  final _connectedController = StreamController<bool>.broadcast();

  WebSocketChannel? _channel;
  StreamSubscription<dynamic>? _subscription;
  Timer? _reconnectTimer;

  String? _serverUrl;
  String? _accessToken;
  bool _disposed = false;
  bool _paused = false;
  bool _shouldReconnect = false;
  bool _connected = false;
  int _attempt = 0;

  Stream<WsEnvelope> get events => _eventsController.stream;
  Stream<bool> get connectionState => _connectedController.stream;
  bool get isConnected => _connected;
  bool get isPaused => _paused;

  /// Converts an HTTP(S) server base URL into a WS(S) `/ws/events` URI.
  static Uri buildEventsUri(String serverUrl, String accessToken) {
    final trimmed = serverUrl.trim().replaceAll(RegExp(r'/+$'), '');
    final base = Uri.parse(trimmed);
    final scheme = base.scheme == 'https' ? 'wss' : 'ws';
    final pathPrefix = base.path.replaceAll(RegExp(r'/+$'), '');
    return base.replace(
      scheme: scheme,
      path: '$pathPrefix/ws/events',
      queryParameters: {'access_token': accessToken},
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

  /// Updates the bearer token used for subsequent reconnects.
  void updateToken(String accessToken) {
    _accessToken = accessToken;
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

    try {
      final uri = buildEventsUri(serverUrl, token);
      final channel = _channelFactory(uri);
      _channel = channel;

      _subscription = channel.stream.listen(
        (raw) {
          if (!_connected) {
            _setConnected(true);
            _attempt = 0;
          }
          _handleMessage(raw);
        },
        onError: (_) {
          _setConnected(false);
          _scheduleReconnect();
        },
        onDone: () {
          _setConnected(false);
          _scheduleReconnect();
        },
        cancelOnError: true,
      );

      // Consider socket active once stream is subscribed; errors transition back.
      _setConnected(true);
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
    final delayMs = math.min(
      baseBackoff.inMilliseconds * multiplier,
      maxBackoff.inMilliseconds,
    );
    _attempt++;

    _reconnectTimer = Timer(Duration(milliseconds: delayMs), () {
      if (!_disposed && !_paused && _shouldReconnect) {
        _openSocket();
      }
    });
  }

  void _closeSocket() {
    _subscription?.cancel();
    _subscription = null;
    final channel = _channel;
    _channel = null;
    if (channel != null) {
      unawaited(channel.sink.close());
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
    _eventsController.close();
    _connectedController.close();
  }
}
