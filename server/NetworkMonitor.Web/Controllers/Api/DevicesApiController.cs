using System.Security.Claims;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using NetworkMonitor.Core.Domain;
using NetworkMonitor.Core.Policy;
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
        var (userId, isAdmin) = GetCaller();
        if (userId is null) return Unauthorized();
        if (string.IsNullOrWhiteSpace(req.Name))
            return BadRequest(new { error = "Device name is required." });
        if (!Enum.IsDefined(req.OsType) || !Enum.IsDefined(req.ClientKind))
            return BadRequest(new { error = "Invalid osType or clientKind." });

        var name = req.Name.Trim();
        if (name.Length > 128)
            return BadRequest(new { error = "Device name must be 128 characters or fewer." });

        if (!IpValidation.TryNormalizeClientIp(req.LanIp, out var lanIp, out var lanErr))
            return BadRequest(new { error = lanErr });
        if (!IpValidation.TryNormalizeClientIp(req.NetBirdIp, out var nbIp, out var nbErr))
            return BadRequest(new { error = nbErr });

        var hostname = TrimToMax(req.Hostname, 255);
        var osVersion = TrimToMax(req.OsVersion, 128);
        var agentVersion = TrimToMax(req.AgentVersion, 64);

        // Prevent standard users from forging ServerCli client kind
        var requestedKind = req.ClientKind == ClientKind.LanOnly || (!isAdmin && req.ClientKind == ClientKind.ServerCli)
            ? ClientKind.DesktopAgent
            : req.ClientKind;

        Device? byNb = nbIp is not null
            ? await db.Devices.FirstOrDefaultAsync(d => d.NetBirdIp == nbIp, ct)
            : null;
        Device? byLan = lanIp is not null
            ? await db.Devices.FirstOrDefaultAsync(d => d.LanIp == lanIp, ct)
            : null;

        // Reject if two different existing devices hold the two requested IPs
        if (byNb is not null && byLan is not null && byNb.Id != byLan.Id)
            return Conflict(new { error = "The supplied LAN IP and NetBird IP are already assigned to different devices." });

        var existing = byNb ?? byLan;

        // Security: never allow claiming unassigned devices (including ServerCli, LAN auto-discovered, or NetBird peers)
        // or another user's device via self-registration. Only the current owner may update their own device record.
        if (existing is not null)
        {
            if (existing.ClientKind == ClientKind.ServerCli)
                return Conflict(new { error = "This IP is already registered to a managed CLI server." });

            if (existing.OwnerUserId != userId.Value)
                return Conflict(new { error = "This IP address is already assigned to another or unassigned device. Ask an Admin to assign ownership." });
        }

        var now = DateTime.UtcNow;
        if (existing is null)
        {
            existing = new Device
            {
                Name = name,
                Hostname = hostname,
                LanIp = lanIp,
                NetBirdIp = nbIp,
                OsType = req.OsType,
                OsVersion = osVersion,
                ClientKind = requestedKind,
                AgentVersion = agentVersion,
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
            existing.Name = name;
            existing.Hostname = hostname ?? existing.Hostname;
            existing.LanIp = lanIp ?? existing.LanIp;
            existing.NetBirdIp = nbIp ?? existing.NetBirdIp;
            existing.OsType = req.OsType != OsType.Unknown ? req.OsType : existing.OsType;
            existing.OsVersion = osVersion ?? existing.OsVersion;
            existing.ClientKind = requestedKind;
            existing.AgentVersion = agentVersion ?? existing.AgentVersion;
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

        if (!IpValidation.TryNormalizeClientIp(req.LanIp, out var lanIp, out var lanErr))
            return BadRequest(new { error = lanErr });
        if (!IpValidation.TryNormalizeClientIp(req.NetBirdIp, out var nbIp, out var nbErr))
            return BadRequest(new { error = nbErr });

        bool ipChanged = false;
        if (lanIp is not null && lanIp != device.LanIp)
        {
            if (await db.Devices.AnyAsync(d => d.Id != device.Id && d.LanIp == lanIp, ct))
                return Conflict(new { error = $"LAN IP '{lanIp}' is already assigned to another device." });

            device.LanIp = lanIp;
            ipChanged = true;
        }
        if (nbIp is not null && nbIp != device.NetBirdIp)
        {
            if (await db.Devices.AnyAsync(d => d.Id != device.Id && d.NetBirdIp == nbIp, ct))
                return Conflict(new { error = $"NetBird IP '{nbIp}' is already assigned to another device." });

            device.NetBirdIp = nbIp;
            ipChanged = true;
        }

        device.AgentVersion = TrimToMax(req.AgentVersion, 64) ?? device.AgentVersion;
        device.FirewallActive = req.FirewallActive;
        device.DnsLocked = req.DnsLocked;
        device.LastSeenUtc = DateTime.UtcNow;

        await db.SaveChangesAsync(ct);
        if (ipChanged)
            await policyCache.ReloadAsync(ct);

        return Ok(new { ok = true, serverTimeUtc = DateTime.UtcNow });
    }

    private static string? TrimToMax(string? value, int maxLen)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var trimmed = value.Trim();
        return trimmed.Length > maxLen ? trimmed[..maxLen] : trimmed;
    }

    private (Guid? UserId, bool IsAdmin) GetCaller()
    {
        var str = User.FindFirstValue(ClaimTypes.NameIdentifier);
        return (Guid.TryParse(str, out var id) ? id : null, User.IsInRole(nameof(UserRole.Admin)));
    }
}
