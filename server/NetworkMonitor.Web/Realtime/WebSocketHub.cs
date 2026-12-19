using System.Collections.Concurrent;
using System.Net.WebSockets;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using Microsoft.AspNetCore.Authentication;
using Microsoft.EntityFrameworkCore;
using NetworkMonitor.Core.Domain;
using NetworkMonitor.Core.Realtime;
using NetworkMonitor.Infrastructure.Auth;
using NetworkMonitor.Infrastructure.Data;

namespace NetworkMonitor.Web.Realtime;

public sealed record WsOutgoingMessage(byte[] Bytes, bool CloseAfter);

public sealed class WsConnection(
    string connectionId,
    bool isAdmin,
    Guid? userId,
    Guid? cliDeviceId,
    HashSet<Guid> ownedDeviceIds)
{
    public string ConnectionId { get; } = connectionId;
    public WebSocket? Socket { get; set; }
    public bool IsAdmin { get; } = isAdmin;
    public Guid? UserId { get; } = userId;
    public Guid? CliDeviceId { get; } = cliDeviceId;
    public HashSet<Guid> OwnedDeviceIds { get; } = ownedDeviceIds;
    public CancellationTokenSource DisconnectCts { get; } = new();
    public Channel<WsOutgoingMessage> SendChannel { get; } = Channel.CreateBounded<WsOutgoingMessage>(
        new BoundedChannelOptions(256)
        {
            FullMode = BoundedChannelFullMode.DropOldest,
            SingleReader = true,
            SingleWriter = false
        });
}

public sealed class WebSocketHub(
    IServiceScopeFactory scopeFactory,
    IJwtTokenService jwtTokenService,
    SetupKeyService setupKeyService,
    IConfiguration configuration,
    ILogger<WebSocketHub> logger) : IRealtimeEventBus
{
    private const int MaxConnectionsPerUser = 16;
    private const int MaxConnectionsPerCliDevice = 4;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    private readonly bool _allowQueryToken = configuration.GetValue("WebSockets:AllowQueryToken", false);
    private readonly Lock _slotLock = new();
    private readonly ConcurrentDictionary<string, WsConnection> _connections = new();

    public bool IsDeviceConnected(Guid deviceId) =>
        _connections.Values.Any(c => c.CliDeviceId == deviceId && c.Socket?.State == WebSocketState.Open);

    public IReadOnlyCollection<Guid> GetConnectedCliDeviceIds() =>
        _connections.Values
            .Where(c => c.CliDeviceId.HasValue && c.Socket?.State == WebSocketState.Open)
            .Select(c => c.CliDeviceId!.Value)
            .Distinct()
            .ToArray();

    public async Task HandleAsync(HttpContext context)
    {
        if (!context.WebSockets.IsWebSocketRequest)
        {
            context.Response.StatusCode = StatusCodes.Status400BadRequest;
            await context.Response.WriteAsync("WebSocket connection required.");
            return;
        }

        var connInfo = await AuthenticateAsync(context);
        if (connInfo is null)
        {
            context.Response.StatusCode = StatusCodes.Status401Unauthorized;
            return;
        }

        var connId = Guid.NewGuid().ToString("N");
        var conn = new WsConnection(
            connId,
            connInfo.Value.IsAdmin,
            connInfo.Value.UserId,
            connInfo.Value.CliDeviceId,
            connInfo.Value.OwnedDeviceIds);

        if (!TryAddConnectionWithLimit(conn))
        {
            context.Response.StatusCode = StatusCodes.Status429TooManyRequests;
            conn.DisconnectCts.Dispose();
            return;
        }

        WebSocket acceptedSocket;
        try
        {
            acceptedSocket = await context.WebSockets.AcceptWebSocketAsync();
        }
        catch
        {
            _connections.TryRemove(connId, out _);
            conn.DisconnectCts.Dispose();
            throw;
        }
        using var _socketScope = acceptedSocket;
        conn.Socket = acceptedSocket;
        logger.LogDebug("WebSocket connected: {ConnId} admin={IsAdmin} user={UserId} cli={CliDeviceId}",
            connId, conn.IsAdmin, conn.UserId, conn.CliDeviceId);

        if (conn.CliDeviceId.HasValue)
        {
            _ = PublishAsync(new RealtimeEvent(
                "device.updated",
                DateTime.UtcNow,
                conn.CliDeviceId,
                conn.UserId,
                new { deviceId = conn.CliDeviceId, online = true }));
        }

        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted, conn.DisconnectCts.Token);
        var writerTask = RunWriterLoopAsync(conn, linkedCts.Token);

        var buffer = new byte[4096];
        try
        {
            while (acceptedSocket.State == WebSocketState.Open && !linkedCts.Token.IsCancellationRequested)
            {
                var result = await acceptedSocket.ReceiveAsync(buffer, linkedCts.Token);
                if (result.MessageType == WebSocketMessageType.Close)
                    break;
            }
        }
        catch (OperationCanceledException) { }
        catch (WebSocketException) { }
        finally
        {
            _connections.TryRemove(connId, out _);
            conn.SendChannel.Writer.TryComplete();
            await linkedCts.CancelAsync();

            try { await writerTask; } catch { }

            if (conn.CliDeviceId.HasValue)
            {
                _ = PublishAsync(new RealtimeEvent(
                    "device.updated",
                    DateTime.UtcNow,
                    conn.CliDeviceId,
                    conn.UserId,
                    new { deviceId = conn.CliDeviceId, online = IsDeviceConnected(conn.CliDeviceId.Value) }));
            }

            if (acceptedSocket.State == WebSocketState.Open || acceptedSocket.State == WebSocketState.CloseReceived)
            {
                using var closeCts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                try { await acceptedSocket.CloseAsync(WebSocketCloseStatus.NormalClosure, "Closed", closeCts.Token); }
                catch { }
            }

            conn.DisconnectCts.Dispose();
        }
    }

    public async Task RefreshUserDevicesAsync(Guid userId)
    {
        using var scope = scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var deviceIds = await db.Devices.AsNoTracking()
            .Where(d => d.OwnerUserId == userId)
            .Select(d => d.Id)
            .ToListAsync();

        foreach (var conn in _connections.Values.Where(c => c.UserId == userId && !c.IsAdmin && !c.CliDeviceId.HasValue))
        {
            lock (conn.OwnedDeviceIds)
            {
                conn.OwnedDeviceIds.Clear();
                foreach (var id in deviceIds) conn.OwnedDeviceIds.Add(id);
            }
        }
    }

    public async Task DisconnectUserAsync(Guid userId)
    {
        var targets = _connections.Values
            .Where(c => c.UserId == userId && !c.CliDeviceId.HasValue)
            .ToList();

        foreach (var conn in targets)
        {
            conn.SendChannel.Writer.TryComplete();
            try { await conn.DisconnectCts.CancelAsync(); } catch { }
        }
    }

    public Task PublishAsync(RealtimeEvent evt, CancellationToken cancellationToken = default)
    {
        if (_connections.IsEmpty) return Task.CompletedTask;

        var payloadBytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new
        {
            type = evt.Type,
            timestampUtc = evt.TimestampUtc,
            deviceId = evt.DeviceId,
            ownerUserId = evt.OwnerUserId,
            payload = evt.Payload
        }, JsonOptions));

        var msg = new WsOutgoingMessage(payloadBytes, CloseAfter: false);
        foreach (var conn in _connections.Values)
        {
            if (conn.Socket?.State != WebSocketState.Open) continue;
            if (!ShouldDeliver(conn, evt)) continue;

            conn.SendChannel.Writer.TryWrite(msg);
        }
        return Task.CompletedTask;
    }

    public Task<bool> SendCommandToDeviceAsync(Guid deviceId, string commandType, object payload, CancellationToken cancellationToken = default)
    {
        var targets = _connections.Values
            .Where(c => c.CliDeviceId == deviceId && c.Socket?.State == WebSocketState.Open)
            .ToList();

        if (targets.Count == 0) return Task.FromResult(false);

        var bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new
        {
            type = commandType,
            timestampUtc = DateTime.UtcNow,
            deviceId,
            ownerUserId = (Guid?)null,
            payload
        }, JsonOptions));

        bool closeAfter = commandType == "command.revoke";
        var msg = new WsOutgoingMessage(bytes, closeAfter);
        foreach (var target in targets)
        {
            target.SendChannel.Writer.TryWrite(msg);
        }
        return Task.FromResult(true);
    }

    private async Task RunWriterLoopAsync(WsConnection conn, CancellationToken ct)
    {
        try
        {
            await foreach (var msg in conn.SendChannel.Reader.ReadAllAsync(ct))
            {
                if (conn.Socket is null || conn.Socket.State != WebSocketState.Open)
                    break;

                await conn.Socket.SendAsync(msg.Bytes, WebSocketMessageType.Text, true, ct);
                if (msg.CloseAfter)
                {
                    conn.SendChannel.Writer.TryComplete();
                    using var closeCts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                    try { await conn.Socket.CloseOutputAsync(WebSocketCloseStatus.PolicyViolation, "Revoked", closeCts.Token); }
                    catch { }
                    try { await conn.DisconnectCts.CancelAsync(); }
                    catch { }
                    break;
                }
            }
        }
        catch (OperationCanceledException) { }
        catch (WebSocketException) { }
        catch (Exception ex)
        {
            logger.LogDebug(ex, "WebSocket writer failed for {ConnId}", conn.ConnectionId);
        }
    }

    private bool TryAddConnectionWithLimit(WsConnection conn)
    {
        lock (_slotLock)
        {
            if (conn.CliDeviceId.HasValue)
            {
                int count = _connections.Values.Count(c => c.CliDeviceId == conn.CliDeviceId.Value);
                if (count >= MaxConnectionsPerCliDevice)
                    return false;
            }
            else if (conn.UserId.HasValue)
            {
                int count = _connections.Values.Count(c => c.UserId == conn.UserId.Value && !c.CliDeviceId.HasValue);
                if (count >= MaxConnectionsPerUser)
                    return false;
            }

            _connections[conn.ConnectionId] = conn;
            return true;
        }
    }

    private static bool ShouldDeliver(WsConnection conn, RealtimeEvent evt)
    {
        if (conn.IsAdmin)
            return true;

        if (evt.Type == "mode.changed")
            return true;

        // Headless CLI device only receives mode.changed and direct commands
        if (conn.CliDeviceId.HasValue)
            return false;

        if (conn.UserId.HasValue)
        {
            if (evt.OwnerUserId == conn.UserId.Value)
                return true;

            if (evt.DeviceId.HasValue)
            {
                lock (conn.OwnedDeviceIds)
                    return conn.OwnedDeviceIds.Contains(evt.DeviceId.Value);
            }
        }

        return false;
    }

    private async Task<(bool IsAdmin, Guid? UserId, Guid? CliDeviceId, HashSet<Guid> OwnedDeviceIds)?> AuthenticateAsync(HttpContext context)
    {
        // 1. CLI Device Token (Header preferred; query string only if explicitly opted in)
        var rawDeviceToken = context.Request.Headers["X-Device-Token"].FirstOrDefault();
        if (string.IsNullOrWhiteSpace(rawDeviceToken) && _allowQueryToken)
            rawDeviceToken = context.Request.Query["device_token"].FirstOrDefault();

        if (!string.IsNullOrWhiteSpace(rawDeviceToken))
        {
            using var scope = scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var deviceToken = await setupKeyService.ValidateDeviceTokenAsync(db, rawDeviceToken, context.RequestAborted);
            if (deviceToken?.Device is null) return null;
            return (false, deviceToken.Device.OwnerUserId, deviceToken.DeviceId, [deviceToken.DeviceId]);
        }

        // 2. Bearer JWT (Header preferred; query string only if explicitly opted in)
        string? rawJwt = null;
        var authHeader = context.Request.Headers.Authorization.FirstOrDefault();
        if (!string.IsNullOrWhiteSpace(authHeader) && authHeader.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
            rawJwt = authHeader["Bearer ".Length..].Trim();
        if (string.IsNullOrWhiteSpace(rawJwt) && _allowQueryToken)
            rawJwt = context.Request.Query["access_token"].FirstOrDefault();

        if (!string.IsNullOrWhiteSpace(rawJwt))
        {
            var principal = jwtTokenService.ValidateAccessToken(rawJwt);
            if (principal is null) return null;
            return await BuildUserConnectionInfoAsync(principal);
        }

        // 3. Admin Cookie Auth (enforce Origin header matches Host to prevent CSWSH)
        var cookieResult = await context.AuthenticateAsync("AdminCookie");
        if (cookieResult.Succeeded && cookieResult.Principal is not null)
        {
            if (!IsSameOriginRequest(context.Request))
            {
                logger.LogWarning("Rejected cross-origin cookie-authenticated WebSocket upgrade from Origin '{Origin}'.",
                    context.Request.Headers.Origin.ToString());
                return null;
            }
            return await BuildUserConnectionInfoAsync(cookieResult.Principal);
        }

        return null;
    }

    private static bool IsSameOriginRequest(HttpRequest request)
    {
        var origin = request.Headers.Origin.FirstOrDefault();
        if (string.IsNullOrWhiteSpace(origin))
            return false;

        if (!Uri.TryCreate(origin, UriKind.Absolute, out var originUri))
            return false;

        if (!string.Equals(originUri.Scheme, request.Scheme, StringComparison.OrdinalIgnoreCase))
            return false;

        if (!string.Equals(originUri.Host, request.Host.Host, StringComparison.OrdinalIgnoreCase))
            return false;

        int expectedPort = request.Host.Port
            ?? (string.Equals(request.Scheme, "https", StringComparison.OrdinalIgnoreCase) ? 443 : 80);
        return originUri.Port == expectedPort;
    }

    private async Task<(bool IsAdmin, Guid? UserId, Guid? CliDeviceId, HashSet<Guid> OwnedDeviceIds)?> BuildUserConnectionInfoAsync(ClaimsPrincipal principal)
    {
        var userIdStr = principal.FindFirstValue(ClaimTypes.NameIdentifier);
        if (!Guid.TryParse(userIdStr, out var userId))
            return null;

        using var scope = scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var user = await db.Users.AsNoTracking()
            .Where(u => u.Id == userId)
            .Select(u => new { u.IsActive, u.Role })
            .FirstOrDefaultAsync();

        if (user is null || !user.IsActive)
            return null;

        bool isAdmin = user.Role == UserRole.Admin;
        var owned = new HashSet<Guid>();
        if (!isAdmin)
        {
            var ids = await db.Devices.AsNoTracking()
                .Where(d => d.OwnerUserId == userId)
                .Select(d => d.Id)
                .ToListAsync();
            foreach (var id in ids) owned.Add(id);
        }

        return (isAdmin, userId, null, owned);
    }
}
