using System.Security.Claims;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using NetworkMonitor.Core.Domain;
using NetworkMonitor.Core.Realtime;
using NetworkMonitor.Infrastructure.Data;
using NetworkMonitor.Infrastructure.Policy;
using NetworkMonitor.Web.Realtime;

namespace NetworkMonitor.Web.Controllers.Api;

public sealed record RegisterDeviceRequest(
    string Name,
    string? Hostname,
    string? LanIp,
    string? NetBirdIp,
    OsType OsType,
    string? OsVersion,
    ClientKind ClientKind,
    string? AgentVersion);

public sealed record HeartbeatRequest(
    string? LanIp,
    string? NetBirdIp,
    string? AgentVersion,
    bool FirewallActive,
    bool DnsLocked);

[ApiController]
[Route("api/v1/devices")]
[Authorize(AuthenticationSchemes = JwtBearerDefaults.AuthenticationScheme)]
public sealed class DevicesApiController(
    AppDbContext db,
    IPolicyCache policyCache,
    WebSocketHub wsHub,
    IRealtimeEventBus eventBus) : ControllerBase
{
    [HttpGet("mine")]
    public async Task<IActionResult> Mine(CancellationToken ct)
    {
        var (userId, isAdmin) = GetCaller();
        if (userId is null) return Unauthorized();

        var query = db.Devices.AsNoTracking();
        if (!isAdmin)
            query = query.Where(d => d.OwnerUserId == userId.Value);

        var devices = await query
            .OrderByDescending(d => d.LastSeenUtc)
            .Select(d => new
            {
                d.Id,
                d.Name,
                d.Hostname,
                d.LanIp,
                d.NetBirdIp,
                osType = d.OsType.ToString(),
                d.OsVersion,
                clientKind = d.ClientKind.ToString(),
                d.AgentVersion,
                d.FirewallActive,
                d.DnsLocked,
                d.OwnerUserId,
                overrideMode = d.OverrideMode.ToString(),
                d.MaintenanceBypassUntilUtc,
                d.IsManagedAgent,
                d.LastSeenUtc
            })
            .ToListAsync(ct);

        return Ok(devices);
    }

    [HttpPost("register")]
    public async Task<IActionResult> Register([FromBody] RegisterDeviceRequest req, CancellationToken ct)
    {
        var (userId, _) = GetCaller();
        if (userId is null) return Unauthorized();
        if (string.IsNullOrWhiteSpace(req.Name))
            return BadRequest(new { error = "Device name is required." });

        var now = DateTime.UtcNow;
        var lanIp = string.IsNullOrWhiteSpace(req.LanIp) ? null : req.LanIp.Trim();
        var nbIp = string.IsNullOrWhiteSpace(req.NetBirdIp) ? null : req.NetBirdIp.Trim();

        Device? existing = null;
        if (nbIp is not null)
            existing = await db.Devices.FirstOrDefaultAsync(d => d.NetBirdIp == nbIp && (d.OwnerUserId == null || d.OwnerUserId == userId), ct);
        if (existing is null && lanIp is not null)
            existing = await db.Devices.FirstOrDefaultAsync(d => d.LanIp == lanIp && (d.OwnerUserId == null || d.OwnerUserId == userId), ct);

        if (existing is null)
        {
            existing = new Device
            {
                Name = req.Name.Trim(),
                Hostname = req.Hostname?.Trim(),
                LanIp = lanIp,
                NetBirdIp = nbIp,
                OsType = req.OsType,
                OsVersion = req.OsVersion?.Trim(),
                ClientKind = req.ClientKind == ClientKind.LanOnly ? ClientKind.DesktopAgent : req.ClientKind,
                AgentVersion = req.AgentVersion?.Trim(),
                OwnerUserId = userId.Value,
                OverrideMode = DeviceOverrideMode.Inherit,
                IsManagedAgent = true,
                LastSeenUtc = now,
                CreatedAtUtc = now
            };
            db.Devices.Add(existing);
        }
        else
        {
            existing.Name = req.Name.Trim();
            existing.Hostname = req.Hostname?.Trim() ?? existing.Hostname;
            existing.LanIp = lanIp ?? existing.LanIp;
            existing.NetBirdIp = nbIp ?? existing.NetBirdIp;
            existing.OsType = req.OsType != OsType.Unknown ? req.OsType : existing.OsType;
            existing.OsVersion = req.OsVersion?.Trim() ?? existing.OsVersion;
            existing.ClientKind = req.ClientKind != ClientKind.LanOnly ? req.ClientKind : existing.ClientKind;
            existing.AgentVersion = req.AgentVersion?.Trim() ?? existing.AgentVersion;
            existing.OwnerUserId = userId.Value;
            existing.IsManagedAgent = true;
            existing.LastSeenUtc = now;
        }

        await db.SaveChangesAsync(ct);
        await policyCache.ReloadAsync(ct);
        await wsHub.RefreshUserDevicesAsync(userId.Value);
        await eventBus.PublishAsync(new RealtimeEvent(
            "device.updated",
            now,
            existing.Id,
            existing.OwnerUserId,
            new { deviceId = existing.Id, name = existing.Name, overrideMode = existing.OverrideMode.ToString(), online = true }), ct);

        return Ok(new
        {
            existing.Id,
            existing.Name,
            existing.LanIp,
            existing.NetBirdIp,
            overrideMode = existing.OverrideMode.ToString()
        });
    }

    [HttpPost("{id:guid}/heartbeat")]
    public async Task<IActionResult> Heartbeat(Guid id, [FromBody] HeartbeatRequest req, CancellationToken ct)
    {
        var (userId, isAdmin) = GetCaller();
        if (userId is null) return Unauthorized();

        var device = await db.Devices.FirstOrDefaultAsync(d => d.Id == id, ct);
        if (device is null) return NotFound();
        if (!isAdmin && device.OwnerUserId != userId.Value) return Forbid();

        bool ipChanged = false;
        if (!string.IsNullOrWhiteSpace(req.LanIp) && req.LanIp.Trim() != device.LanIp)
        {
            device.LanIp = req.LanIp.Trim();
            ipChanged = true;
        }
        if (!string.IsNullOrWhiteSpace(req.NetBirdIp) && req.NetBirdIp.Trim() != device.NetBirdIp)
        {
            device.NetBirdIp = req.NetBirdIp.Trim();
            ipChanged = true;
        }

        device.AgentVersion = req.AgentVersion?.Trim() ?? device.AgentVersion;
        device.FirewallActive = req.FirewallActive;
        device.DnsLocked = req.DnsLocked;
        device.LastSeenUtc = DateTime.UtcNow;

        await db.SaveChangesAsync(ct);
        if (ipChanged)
            await policyCache.ReloadAsync(ct);

        return Ok(new { ok = true, serverTimeUtc = DateTime.UtcNow });
    }

    private (Guid? UserId, bool IsAdmin) GetCaller()
    {
        var str = User.FindFirstValue(ClaimTypes.NameIdentifier);
        return (Guid.TryParse(str, out var id) ? id : null, User.IsInRole(nameof(UserRole.Admin)));
    }
}
