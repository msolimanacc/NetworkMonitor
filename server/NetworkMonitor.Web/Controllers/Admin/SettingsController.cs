using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using NetworkMonitor.Core.Domain;
using NetworkMonitor.Infrastructure.Auth;
using NetworkMonitor.Infrastructure.Data;
using NetworkMonitor.Infrastructure.NetBird;
using NetworkMonitor.Infrastructure.Policy;

namespace NetworkMonitor.Web.Controllers.Admin;

[Authorize(AuthenticationSchemes = "AdminCookie", Roles = "Admin")]
public sealed class SettingsController(
    AppDbContext db,
    IPolicyCache policyCache,
    NetBirdSyncHostedService netBirdSync,
    ISecretProtector secretProtector) : Controller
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
        if (!string.IsNullOrWhiteSpace(netBirdApiUrl))
        {
            var trimmedNb = netBirdApiUrl.Trim();
            if (!Uri.TryCreate(trimmedNb, UriKind.Absolute, out var nbUri) || nbUri.Scheme != Uri.UriSchemeHttps)
            {
                TempData["Error"] = "NetBird Management API URL must be a valid https:// URL.";
                return RedirectToAction(nameof(Index));
            }
        }

        if (!string.IsNullOrWhiteSpace(upstreamDoHServers))
        {
            foreach (var raw in upstreamDoHServers.Split([',', ';', '\n', '\r'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                if (!Uri.TryCreate(raw, UriKind.Absolute, out var dohUri) || dohUri.Scheme != Uri.UriSchemeHttps)
                {
                    TempData["Error"] = $"Upstream DoH server '{raw}' must be a valid https:// URL.";
                    return RedirectToAction(nameof(Index));
                }
            }
        }

        var safeMode = Enum.TryParse<BlockedResponseMode>(blockedResponseMode, true, out var parsedMode)
            ? parsedMode.ToString()
            : BlockedResponseMode.ZeroIp.ToString();

        var safeTtl = int.TryParse(blockedTtlSeconds, out var parsedTtl)
            ? Math.Clamp(parsedTtl, 1, 300).ToString()
            : "5";

        var safeRetention = int.TryParse(logRetentionDays, out var parsedDays)
            ? Math.Clamp(parsedDays, 1, 3650).ToString()
            : "30";

        var updates = new Dictionary<string, string>
        {
            [SettingKeys.BlockedResponseMode] = safeMode,
            [SettingKeys.BlockedTtlSeconds] = safeTtl,
            [SettingKeys.UpstreamDoHServers] = upstreamDoHServers?.Trim() ?? string.Empty,
            [SettingKeys.UpstreamUdpServers] = upstreamUdpServers?.Trim() ?? string.Empty,
            [SettingKeys.LogRetentionDays] = safeRetention,
            [SettingKeys.ProtectedDomains] = protectedDomains?.Trim() ?? string.Empty,
            [SettingKeys.NetBirdApiUrl] = netBirdApiUrl?.Trim() ?? string.Empty
        };

        // Only overwrite token if provided (keeps existing token if input left blank)
        if (!string.IsNullOrWhiteSpace(netBirdApiToken))
            updates[SettingKeys.NetBirdApiToken] = secretProtector.Protect(netBirdApiToken.Trim());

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
