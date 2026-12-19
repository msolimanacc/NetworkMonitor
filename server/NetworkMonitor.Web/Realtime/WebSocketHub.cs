using System.Collections.Concurrent;
using System.Net.WebSockets;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication;
using Microsoft.EntityFrameworkCore;
using NetworkMonitor.Core.Domain;
using NetworkMonitor.Core.Realtime;
using NetworkMonitor.Infrastructure.Auth;
using NetworkMonitor.Infrastructure.Data;

namespace NetworkMonitor.Web.Realtime;

public sealed record WsConnection(
    string ConnectionId,
    WebSocket Socket,
    bool IsAdmin,
    Guid? UserId,
    Guid? CliDeviceId,
    HashSet<Guid> OwnedDeviceIds,
    SemaphoreSlim SendLock);

public sealed class WebSocketHub(
    IServiceScopeFactory scopeFactory,
    IJwtTokenService jwtTokenService,
    SetupKeyService setupKeyService,
    ILogger<WebSocketHub> logger) : IRealtimeEventBus
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    private readonly ConcurrentDictionary<string, WsConnection> _connections = new();

    public bool IsDeviceConnected(Guid deviceId) =>
        _connections.Values.Any(c => c.CliDeviceId == deviceId && c.Socket.State == WebSocketState.Open);

    public IReadOnlyCollection<Guid> GetConnectedCliDeviceIds() =>
        _connections.Values
            .Where(c => c.CliDeviceId.HasValue && c.Socket.State == WebSocketState.Open)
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

        using var socket = await context.WebSockets.AcceptWebSocketAsync();
        var connId = Guid.NewGuid().ToString("N");
        var conn = new WsConnection(
            connId,
            socket,
            connInfo.Value.IsAdmin,
            connInfo.Value.UserId,
            connInfo.Value.CliDeviceId,
            connInfo.Value.OwnedDeviceIds,
            new SemaphoreSlim(1, 1));

        _connections[connId] = conn;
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

        var buffer = new byte[4096];
        try
        {
            while (socket.State == WebSocketState.Open && !context.RequestAborted.IsCancellationRequested)
            {
                var result = await socket.ReceiveAsync(buffer, context.RequestAborted);
                if (result.MessageType == WebSocketMessageType.Close)
                    break;
            }
        }
        catch (OperationCanceledException) { }
        catch (WebSocketException) { }
        finally
        {
            _connections.TryRemove(connId, out _);
            conn.SendLock.Dispose();

            if (conn.CliDeviceId.HasValue)
            {
                _ = PublishAsync(new RealtimeEvent(
                    "device.updated",
                    DateTime.UtcNow,
                    conn.CliDeviceId,
                    conn.UserId,
                    new { deviceId = conn.CliDeviceId, online = IsDeviceConnected(conn.CliDeviceId.Value) }));
            }

            if (socket.State == WebSocketState.Open || socket.State == WebSocketState.CloseReceived)
            {
                try { await socket.CloseAsync(WebSocketCloseStatus.NormalClosure, "Closed", CancellationToken.None); }
                catch { }
            }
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

        foreach (var conn in _connections.Values.Where(c => c.UserId == userId && !c.IsAdmin))
        {
            lock (conn.OwnedDeviceIds)
            {
                conn.OwnedDeviceIds.Clear();
                foreach (var id in deviceIds) conn.OwnedDeviceIds.Add(id);
            }
        }
    }

    public async Task PublishAsync(RealtimeEvent evt, CancellationToken cancellationToken = default)
    {
        if (_connections.IsEmpty) return;

        var payloadBytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new
        {
            type = evt.Type,
            timestampUtc = evt.TimestampUtc,
            deviceId = evt.DeviceId,
            ownerUserId = evt.OwnerUserId,
            payload = evt.Payload
        }, JsonOptions));

        foreach (var conn in _connections.Values)
        {
            if (conn.Socket.State != WebSocketState.Open) continue;
            if (!ShouldDeliver(conn, evt)) continue;

            _ = SendBytesAsync(conn, payloadBytes, closeAfter: false);
        }
        await Task.CompletedTask;
    }

    public async Task<bool> SendCommandToDeviceAsync(Guid deviceId, string commandType, object payload, CancellationToken cancellationToken = default)
    {
        var targets = _connections.Values
            .Where(c => c.CliDeviceId == deviceId && c.Socket.State == WebSocketState.Open)
            .ToList();

        if (targets.Count == 0) return false;

        var bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new
        {
            type = commandType,
            timestampUtc = DateTime.UtcNow,
            deviceId,
            ownerUserId = (Guid?)null,
            payload
        }, JsonOptions));

        bool closeAfter = commandType == "command.revoke";
        foreach (var target in targets)
        {
            await SendBytesAsync(target, bytes, closeAfter);
        }
        return true;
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

    private async Task SendBytesAsync(WsConnection conn, byte[] bytes, bool closeAfter)
    {
        if (conn.Socket.State != WebSocketState.Open) return;
        try
        {
            await conn.SendLock.WaitAsync();
            if (conn.Socket.State != WebSocketState.Open) return;

            await conn.Socket.SendAsync(bytes, WebSocketMessageType.Text, true, CancellationToken.None);
            if (closeAfter)
            {
                await conn.Socket.CloseAsync(WebSocketCloseStatus.PolicyViolation, "Revoked", CancellationToken.None);
            }
        }
        catch (Exception ex)
        {
            logger.LogDebug(ex, "WebSocket send failed for {ConnId}", conn.ConnectionId);
        }
        finally
        {
            try { conn.SendLock.Release(); } catch (ObjectDisposedException) { }
        }
    }

    private async Task<(bool IsAdmin, Guid? UserId, Guid? CliDeviceId, HashSet<Guid> OwnedDeviceIds)?> AuthenticateAsync(HttpContext context)
    {
        // 1. CLI Device Token (Header or Query)
        var rawDeviceToken = context.Request.Headers["X-Device-Token"].FirstOrDefault()
            ?? context.Request.Query["device_token"].FirstOrDefault();
        if (!string.IsNullOrWhiteSpace(rawDeviceToken))
        {
            using var scope = scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var deviceToken = await setupKeyService.ValidateDeviceTokenAsync(db, rawDeviceToken, context.RequestAborted);
            if (deviceToken?.Device is null) return null;
            return (false, deviceToken.Device.OwnerUserId, deviceToken.DeviceId, [deviceToken.DeviceId]);
        }

        // 2. Bearer JWT (Header or Query)
        string? rawJwt = null;
        var authHeader = context.Request.Headers.Authorization.FirstOrDefault();
        if (!string.IsNullOrWhiteSpace(authHeader) && authHeader.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
            rawJwt = authHeader["Bearer ".Length..].Trim();
        rawJwt ??= context.Request.Query["access_token"].FirstOrDefault();

        if (!string.IsNullOrWhiteSpace(rawJwt))
        {
            var principal = jwtTokenService.ValidateAccessToken(rawJwt);
            if (principal is null) return null;
            return await BuildUserConnectionInfoAsync(principal);
        }

        // 3. Admin Cookie Auth
        var cookieResult = await context.AuthenticateAsync("AdminCookie");
        if (cookieResult.Succeeded && cookieResult.Principal is not null)
        {
            return await BuildUserConnectionInfoAsync(cookieResult.Principal);
        }

        return null;
    }

    private async Task<(bool IsAdmin, Guid? UserId, Guid? CliDeviceId, HashSet<Guid> OwnedDeviceIds)?> BuildUserConnectionInfoAsync(ClaimsPrincipal principal)
    {
        var userIdStr = principal.FindFirstValue(ClaimTypes.NameIdentifier);
        if (!Guid.TryParse(userIdStr, out var userId))
            return null;

        bool isAdmin = principal.IsInRole(nameof(UserRole.Admin));
        var owned = new HashSet<Guid>();
        if (!isAdmin)
        {
            using var scope = scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var ids = await db.Devices.AsNoTracking()
                .Where(d => d.OwnerUserId == userId)
                .Select(d => d.Id)
                .ToListAsync();
            foreach (var id in ids) owned.Add(id);
        }

        return (isAdmin, userId, null, owned);
    }
}
