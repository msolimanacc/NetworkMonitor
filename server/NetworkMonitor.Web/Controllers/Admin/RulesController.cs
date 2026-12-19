using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using NetworkMonitor.Core.Domain;
using NetworkMonitor.Core.Policy;
using NetworkMonitor.Core.Realtime;
using NetworkMonitor.Infrastructure.Data;
using NetworkMonitor.Infrastructure.Policy;

namespace NetworkMonitor.Web.Controllers.Admin;

[Authorize(AuthenticationSchemes = "AdminCookie", Roles = "Admin")]
public sealed class RulesController(
    AppDbContext db,
    IPolicyCache policyCache,
    IRealtimeEventBus eventBus) : Controller
{
    public async Task<IActionResult> Index(string tab = "global", CancellationToken ct = default)
    {
        var rules = await db.DnsRules
            .Include(r => r.Device)
            .Include(r => r.User)
            .AsNoTracking()
            .OrderByDescending(r => r.CreatedAtUtc)
            .ToListAsync(ct);

        ViewData["Tab"] = tab;
        ViewData["Devices"] = await db.Devices.AsNoTracking().OrderBy(d => d.Name).ToListAsync(ct);
        ViewData["Users"] = await db.Users.AsNoTracking().OrderBy(u => u.Username).ToListAsync(ct);
        ViewData["Presets"] = BuiltInServicePresets.All;
        return View(rules);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Add(
        string pattern,
        DomainMatchType matchType,
        RuleAction action,
        RuleScope scope,
        Guid? deviceId,
        Guid? userId,
        int? durationMinutes,
        string? note,
        CancellationToken ct)
    {
        var norm = PolicyEvaluator.NormalizeDomain(pattern);
        if (string.IsNullOrWhiteSpace(norm) || norm.Length > 255)
        {
            TempData["Error"] = "Please enter a valid domain pattern (1-255 characters).";
            return RedirectToAction(nameof(Index));
        }

        if (!Enum.IsDefined(matchType) || !Enum.IsDefined(action) || !Enum.IsDefined(scope))
        {
            TempData["Error"] = "Invalid rule option.";
            return RedirectToAction(nameof(Index));
        }

        var cleanNote = string.IsNullOrWhiteSpace(note) ? null : note.Trim();
        if (cleanNote?.Length > 255) cleanNote = cleanNote[..255];
        int? clampedMinutes = durationMinutes is > 0 ? Math.Clamp(durationMinutes.Value, 1, 525_600) : null;

        Guid? adminId = Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var id) ? id : null;
        var now = DateTime.UtcNow;

        var rule = new DnsRule
        {
            Pattern = norm,
            MatchType = matchType,
            Action = scope == RuleScope.GlobalHardBlock ? RuleAction.Deny
                : scope == RuleScope.GlobalHardAllow ? RuleAction.Allow
                : action,
            Scope = scope,
            DeviceId = scope == RuleScope.Device ? deviceId : null,
            UserId = scope == RuleScope.User ? userId : null,
            ExpiresAtUtc = clampedMinutes.HasValue ? now.AddMinutes(clampedMinutes.Value) : null,
            CreatedByUserId = adminId,
            Note = cleanNote,
            IsEnabled = true,
            CreatedAtUtc = now
        };

        db.DnsRules.Add(rule);
        await db.SaveChangesAsync(ct);
        await policyCache.ReloadAsync(ct);
        await eventBus.PublishAsync(new RealtimeEvent(
            "rule.changed",
            now,
            rule.DeviceId,
            rule.UserId,
            new { action = "added", ruleId = rule.Id, pattern = rule.Pattern, scope = rule.Scope.ToString() }), ct);

        TempData["Success"] = $"Added rule for '{norm}'.";
        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> ApplyPreset(string key, RuleScope scope, Guid? deviceId, int? durationMinutes, CancellationToken ct)
    {
        var preset = BuiltInServicePresets.Find(key);
        if (preset is null) return NotFound();

        Guid? adminId = Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var id) ? id : null;
        var now = DateTime.UtcNow;

        var existing = await db.DnsRules
            .Where(r => r.PresetKey == preset.Key && r.Scope == scope && r.DeviceId == (scope == RuleScope.Device ? deviceId : null))
            .ToListAsync(ct);
        db.DnsRules.RemoveRange(existing);

        int? clampedMinutes = durationMinutes is > 0 ? Math.Clamp(durationMinutes.Value, 1, 525_600) : null;
        foreach (var domain in preset.Domains)
        {
            db.DnsRules.Add(new DnsRule
            {
                Pattern = PolicyEvaluator.NormalizeDomain(domain),
                MatchType = DomainMatchType.Wildcard,
                Action = RuleAction.Allow,
                Scope = scope == RuleScope.GlobalHardBlock ? RuleScope.GlobalHardAllow : scope,
                DeviceId = scope == RuleScope.Device ? deviceId : null,
                PresetKey = preset.Key,
                ExpiresAtUtc = clampedMinutes.HasValue ? now.AddMinutes(clampedMinutes.Value) : null,
                CreatedByUserId = adminId,
                Note = $"Preset: {preset.DisplayName}",
                IsEnabled = true,
                CreatedAtUtc = now
            });
        }

        await db.SaveChangesAsync(ct);
        await policyCache.ReloadAsync(ct);

        TempData["Success"] = $"Applied preset '{preset.DisplayName}' ({preset.Domains.Count} domains).";
        return RedirectToAction(nameof(Index), new { tab = "presets" });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Delete(Guid id, CancellationToken ct)
    {
        var rule = await db.DnsRules.FindAsync([id], ct);
        if (rule is null) return NotFound();

        db.DnsRules.Remove(rule);
        await db.SaveChangesAsync(ct);
        await policyCache.ReloadAsync(ct);

        TempData["Success"] = $"Deleted rule '{rule.Pattern}'.";
        return RedirectToAction(nameof(Index));
    }
}
