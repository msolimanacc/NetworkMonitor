using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using NetworkMonitor.Core.Domain;
using NetworkMonitor.Core.Policy;
using NetworkMonitor.Core.Realtime;
using NetworkMonitor.Infrastructure.Data;
using NetworkMonitor.Infrastructure.Policy;
using NetworkMonitor.Web.Realtime;

namespace NetworkMonitor.Web.Controllers.Admin;

[Authorize(AuthenticationSchemes = "AdminCookie", Roles = "Admin")]
public sealed class DashboardController(
    AppDbContext db,
    IPolicyCache policyCache,
    WebSocketHub wsHub,
    IRealtimeEventBus eventBus) : Controller
{
    public async Task<IActionResult> Index(CancellationToken ct)
    {
        var now = DateTime.UtcNow;
        var since24h = now.AddHours(-24);
        var snapshot = policyCache.GetSnapshot();

        var totalQueries = await db.DnsQueryLogs.CountAsync(l => l.TimestampUtc >= since24h, ct);
        var blockedQueries = await db.DnsQueryLogs.CountAsync(l => l.TimestampUtc >= since24h && l.ActionTaken == RuleAction.Deny, ct);
        var allowedQueries = totalQueries - blockedQueries;
        var pendingRequests = await db.ApprovalRequests.CountAsync(r => r.Status == ApprovalRequestStatus.Pending, ct);
        var totalDevices = await db.Devices.CountAsync(ct);
        var cliServersCount = await db.Devices.CountAsync(d => d.ClientKind == ClientKind.ServerCli, ct);
        var onlineCliCount = wsHub.GetConnectedCliDeviceIds().Count;

        var topBlocked = await db.DnsQueryLogs
            .AsNoTracking()
            .Where(l => l.TimestampUtc >= since24h && l.ActionTaken == RuleAction.Deny)
            .GroupBy(l => l.Domain)
            .Select(g => new { Domain = g.Key, Count = g.Count() })
            .OrderByDescending(x => x.Count)
            .Take(8)
            .ToListAsync(ct);

        var recentLogs = await db.DnsQueryLogs
            .AsNoTracking()
            .OrderByDescending(l => l.TimestampUtc)
            .Take(25)
            .ToListAsync(ct);

        ViewData["MasterMode"] = snapshot.MasterMode;
        ViewData["TotalQueries"] = totalQueries;
        ViewData["BlockedQueries"] = blockedQueries;
        ViewData["AllowedQueries"] = allowedQueries;
        ViewData["PendingRequests"] = pendingRequests;
        ViewData["TotalDevices"] = totalDevices;
        ViewData["CliServersCount"] = cliServersCount;
        ViewData["OnlineCliCount"] = onlineCliCount;
        ViewData["TopBlockedLabels"] = topBlocked.Select(x => x.Domain).ToArray();
        ViewData["TopBlockedCounts"] = topBlocked.Select(x => x.Count).ToArray();
        ViewData["RecentLogs"] = recentLogs;

        return View();
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> SetMasterMode(MasterMode mode, CancellationToken ct)
    {
        var setting = await db.SystemSettings.FindAsync([SettingKeys.MasterMode], ct);
        if (setting is null)
        {
            db.SystemSettings.Add(new SystemSetting
            {
                Key = SettingKeys.MasterMode,
                Value = mode.ToString(),
                UpdatedAtUtc = DateTime.UtcNow
            });
        }
        else
        {
            setting.Value = mode.ToString();
            setting.UpdatedAtUtc = DateTime.UtcNow;
        }

        await db.SaveChangesAsync(ct);
        await policyCache.ReloadAsync(ct);
        await eventBus.PublishAsync(new RealtimeEvent(
            "mode.changed",
            DateTime.UtcNow,
            null,
            null,
            new { masterMode = mode.ToString() }), ct);

        TempData["Success"] = $"Master mode switched to {mode}.";
        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> QuickAction(string domain, RuleAction action, int? durationMinutes, RuleScope scope = RuleScope.GlobalHardAllow, CancellationToken ct = default)
    {
        var norm = PolicyEvaluator.NormalizeDomain(domain);
        if (string.IsNullOrWhiteSpace(norm) || norm.Length > 255)
            return RedirectToAction(nameof(Index));

        if (!Enum.IsDefined(action) || !Enum.IsDefined(scope))
            return RedirectToAction(nameof(Index));

        Guid? adminId = Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var aid) ? aid : null;
        int? clampedMinutes = durationMinutes is > 0 ? Math.Clamp(durationMinutes.Value, 1, 525_600) : null;
        var actualScope = action == RuleAction.Deny ? RuleScope.GlobalHardBlock : scope;
        var now = DateTime.UtcNow;
        var rule = new DnsRule
        {
            Pattern = norm,
            MatchType = DomainMatchType.Wildcard,
            Action = action,
            Scope = actualScope,
            ExpiresAtUtc = clampedMinutes.HasValue ? now.AddMinutes(clampedMinutes.Value) : null,
            CreatedByUserId = adminId,
            Note = "Quick action from Dashboard",
            IsEnabled = true,
            CreatedAtUtc = now
        };
        db.DnsRules.Add(rule);
        await db.SaveChangesAsync(ct);
        await policyCache.ReloadAsync(ct);
        await eventBus.PublishAsync(new RealtimeEvent(
            "rule.changed",
            now,
            null,
            null,
            new { action = "added", ruleId = rule.Id, pattern = norm, scope = actualScope.ToString() }), ct);

        TempData["Success"] = $"{(action == RuleAction.Allow ? "Allowed" : "Hard-Blocked")} {norm}.";
        return RedirectToAction(nameof(Index));
    }

    public IActionResult Error() => View();
}
