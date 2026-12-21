using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using NetworkMonitor.Core.Domain;
using NetworkMonitor.Core.Realtime;
using NetworkMonitor.Infrastructure.Data;
using NetworkMonitor.Infrastructure.Policy;
using NetworkMonitor.Web.Realtime;

namespace NetworkMonitor.Web.Controllers.Admin;

[Authorize(AuthenticationSchemes = "AdminCookie", Roles = "Admin")]
public sealed class DevicesController(
    AppDbContext db,
    IPolicyCache policyCache,
    WebSocketHub wsHub,
    IRealtimeEventBus eventBus) : Controller
{
    public async Task<IActionResult> Index(string tab = "all", CancellationToken ct = default)
    {
        var query = db.Devices
            .Include(d => d.OwnerUser)
            .Include(d => d.SetupKey)
            .AsNoTracking();

        query = tab.ToLowerInvariant() switch
        {
            "cli" => query.Where(d => d.ClientKind == ClientKind.ServerCli),
            "managed" => query.Where(d => d.ClientKind == ClientKind.DesktopAgent || d.ClientKind == ClientKind.MobileApp),
            "unassigned" => query.Where(d => d.OwnerUserId == null && d.ClientKind == ClientKind.LanOnly),
            _ => query
        };

        var devices = await query.OrderByDescending(d => d.LastSeenUtc).ToListAsync(ct);
        ViewData["Tab"] = tab;
        ViewData["ConnectedCliIds"] = wsHub.GetConnectedCliDeviceIds().ToHashSet();
        ViewData["Users"] = await db.Users.AsNoTracking().OrderBy(u => u.Username).ToListAsync(ct);
        return View(devices);
    }

    public async Task<IActionResult> Details(Guid id, CancellationToken ct)
    {
        var device = await db.Devices
            .Include(d => d.OwnerUser)
            .Include(d => d.SetupKey)
            .Include(d => d.DeviceTokens)
            .FirstOrDefaultAsync(d => d.Id == id, ct);

        if (device is null) return NotFound();

        ViewData["Users"] = await db.Users.AsNoTracking().OrderBy(u => u.Username).ToListAsync(ct);
        ViewData["IsCliOnline"] = wsHub.IsDeviceConnected(device.Id);
        ViewData["RecentLogs"] = await db.DnsQueryLogs
            .AsNoTracking()
            .Where(l => l.DeviceId == id)
            .OrderByDescending(l => l.TimestampUtc)
            .Take(40)
            .ToListAsync(ct);
        ViewData["DeviceRules"] = await db.DnsRules
            .AsNoTracking()
            .Where(r => r.DeviceId == id)
            .OrderByDescending(r => r.CreatedAtUtc)
            .ToListAsync(ct);

        return View(device);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Update(Guid id, string name, Guid? ownerUserId, DeviceOverrideMode overrideMode, CancellationToken ct)
    {
        var device = await db.Devices.FindAsync([id], ct);
        if (device is null) return NotFound();

        var previousOwnerId = device.OwnerUserId;
        var cleanName = string.IsNullOrWhiteSpace(name) ? device.Name : name.Trim();
        device.Name = cleanName.Length > 128 ? cleanName[..128] : cleanName;
        device.OwnerUserId = ownerUserId;
        device.OverrideMode = Enum.IsDefined(overrideMode) ? overrideMode : device.OverrideMode;

        await db.SaveChangesAsync(ct);
        await policyCache.ReloadAsync(ct);
        if (previousOwnerId.HasValue && previousOwnerId != ownerUserId)
            await wsHub.RefreshUserDevicesAsync(previousOwnerId.Value);
        if (ownerUserId.HasValue)
            await wsHub.RefreshUserDevicesAsync(ownerUserId.Value);

        await eventBus.PublishAsync(new RealtimeEvent(
            "device.updated",
            DateTime.UtcNow,
            device.Id,
            device.OwnerUserId,
            new { deviceId = device.Id, name = device.Name, overrideMode = device.OverrideMode.ToString() }), ct);

        if (device.ClientKind == ClientKind.ServerCli)
            await eventBus.SendCommandToDeviceAsync(device.Id, "command.sync_policy", new { reason = "override_changed" }, ct);

        TempData["Success"] = $"Updated device '{device.Name}'.";
        return RedirectToAction(nameof(Details), new { id });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> MaintenanceBypass(Guid id, int minutes, CancellationToken ct)
    {
        var device = await db.Devices.FindAsync([id], ct);
        if (device is null) return NotFound();

        int clampedMinutes = minutes > 0 ? Math.Clamp(minutes, 1, 525_600) : 0;
        device.MaintenanceBypassUntilUtc = clampedMinutes > 0 ? DateTime.UtcNow.AddMinutes(clampedMinutes) : null;
        await db.SaveChangesAsync(ct);
        await policyCache.ReloadAsync(ct);

        if (device.ClientKind == ClientKind.ServerCli)
            await eventBus.SendCommandToDeviceAsync(device.Id, "command.sync_policy", new { reason = "maintenance_bypass" }, ct);

        TempData["Success"] = clampedMinutes > 0
            ? $"Maintenance bypass enabled for {clampedMinutes} minutes on '{device.Name}'."
            : $"Maintenance bypass ended on '{device.Name}'.";
        return RedirectToAction(nameof(Details), new { id });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> SendCliCommand(Guid id, string command, CancellationToken ct)
    {
        var device = await db.Devices.FindAsync([id], ct);
        if (device is null) return NotFound();

        bool sent = command switch
        {
            "sync_policy" => await eventBus.SendCommandToDeviceAsync(id, "command.sync_policy", new { reason = "admin_requested" }, ct),
            "enable_enforcement" => await eventBus.SendCommandToDeviceAsync(id, "command.set_enforcement", new { enabled = true }, ct),
            "disable_enforcement" => await eventBus.SendCommandToDeviceAsync(id, "command.set_enforcement", new { enabled = false }, ct),
            _ => false
        };

        TempData["Success"] = sent
            ? $"Sent '{command}' live to '{device.Name}'."
            : $"Device '{device.Name}' is not currently connected via WebSocket. Command will apply on next sync.";
        return RedirectToAction(nameof(Details), new { id });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> RevokeCliTokens(Guid id, CancellationToken ct)
    {
        var device = await db.Devices.Include(d => d.DeviceTokens).FirstOrDefaultAsync(d => d.Id == id, ct);
        if (device is null) return NotFound();

        var now = DateTime.UtcNow;
        foreach (var token in device.DeviceTokens.Where(t => !t.IsRevoked))
        {
            token.IsRevoked = true;
            token.RevokedAtUtc = now;
        }
        device.FirewallActive = false;
        device.DnsLocked = false;
        await db.SaveChangesAsync(ct);

        await eventBus.SendCommandToDeviceAsync(id, "command.revoke", new { reason = "revoked_by_admin" }, ct);
        TempData["Success"] = $"Revoked all CLI tokens for '{device.Name}'.";
        return RedirectToAction(nameof(Details), new { id });
    }
}
