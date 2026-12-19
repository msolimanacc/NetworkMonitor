using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using NetworkMonitor.Core.Domain;
using NetworkMonitor.Infrastructure.Data;
using NetworkMonitor.Infrastructure.NetBird;
using NetworkMonitor.Infrastructure.Policy;

namespace NetworkMonitor.Web.Controllers.Admin;

[Authorize(AuthenticationSchemes = "AdminCookie", Roles = "Admin")]
public sealed class SettingsController(
    AppDbContext db,
    IPolicyCache policyCache,
    NetBirdSyncHostedService netBirdSync) : Controller
{
    public async Task<IActionResult> Index(CancellationToken ct)
    {
        var settings = await db.SystemSettings.AsNoTracking().ToDictionaryAsync(s => s.Key, s => s.Value, ct);
        return View(settings);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Save(
        string blockedResponseMode,
        string blockedTtlSeconds,
        string upstreamDoHServers,
        string upstreamUdpServers,
        string logRetentionDays,
        string protectedDomains,
        string netBirdApiUrl,
        string netBirdApiToken,
        CancellationToken ct)
    {
        var updates = new Dictionary<string, string>
        {
            [SettingKeys.BlockedResponseMode] = blockedResponseMode ?? BlockedResponseMode.ZeroIp.ToString(),
            [SettingKeys.BlockedTtlSeconds] = blockedTtlSeconds ?? "5",
            [SettingKeys.UpstreamDoHServers] = upstreamDoHServers ?? string.Empty,
            [SettingKeys.UpstreamUdpServers] = upstreamUdpServers ?? string.Empty,
            [SettingKeys.LogRetentionDays] = logRetentionDays ?? "30",
            [SettingKeys.ProtectedDomains] = protectedDomains ?? string.Empty,
            [SettingKeys.NetBirdApiUrl] = netBirdApiUrl?.Trim() ?? string.Empty
        };

        // Only overwrite token if provided (keeps existing token if input left blank)
        if (!string.IsNullOrWhiteSpace(netBirdApiToken))
            updates[SettingKeys.NetBirdApiToken] = netBirdApiToken.Trim();

        foreach (var (key, value) in updates)
        {
            var existing = await db.SystemSettings.FindAsync([key], ct);
            if (existing is null)
                db.SystemSettings.Add(new SystemSetting { Key = key, Value = value, UpdatedAtUtc = DateTime.UtcNow });
            else
            {
                existing.Value = value;
                existing.UpdatedAtUtc = DateTime.UtcNow;
            }
        }

        await db.SaveChangesAsync(ct);
        await policyCache.ReloadAsync(ct);

        TempData["Success"] = "Settings saved and policy cache reloaded.";
        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> SyncNetBird(CancellationToken ct)
    {
        var result = await netBirdSync.SyncNowAsync(ct);
        TempData[result.Success ? "Success" : "Error"] = result.Message;
        return RedirectToAction(nameof(Index));
    }
}
