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

namespace NetworkMonitor.Web.Controllers.Api;

public sealed record CreateRuleRequest(
    string Pattern,
    DomainMatchType MatchType = DomainMatchType.Wildcard,
    RuleAction Action = RuleAction.Allow,
    RuleScope Scope = RuleScope.Device,
    Guid? DeviceId = null,
    int? DurationMinutes = null,
    string? Note = null);

public sealed record TogglePresetRequest(
    bool Enabled,
    RuleScope Scope = RuleScope.Device,
    Guid? DeviceId = null,
    int? DurationMinutes = null);

[ApiController]
[Route("api/v1")]
[Authorize(AuthenticationSchemes = JwtBearerDefaults.AuthenticationScheme)]
public sealed class RulesApiController(
    AppDbContext db,
    IPolicyCache policyCache,
    IRealtimeEventBus eventBus) : ControllerBase
{
    private const int MaxDurationMinutes = 525_600; // 1 year

    [HttpGet("rules")]
    public async Task<IActionResult> ListRules(CancellationToken ct)
    {
        var (userId, isAdmin) = GetCaller();
        if (userId is null) return Unauthorized();

        var user = await db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == userId.Value, ct);
        if (user is null || !user.IsActive) return Unauthorized();

        var query = db.DnsRules.AsNoTracking();
        HashSet<Guid> myDeviceIds = [];
        if (!isAdmin)
        {
            var ids = await db.Devices.AsNoTracking()
                .Where(d => d.OwnerUserId == userId.Value)
                .Select(d => d.Id)
                .ToListAsync(ct);
            myDeviceIds = ids.ToHashSet();

            query = query.Where(r =>
                r.Scope == RuleScope.GlobalHardBlock
                || r.Scope == RuleScope.GlobalHardAllow
                || r.UserId == userId.Value
                || (r.DeviceId.HasValue && myDeviceIds.Contains(r.DeviceId.Value)));
        }

        var rows = await query
            .OrderByDescending(r => r.CreatedAtUtc)
            .ToListAsync(ct);

        var rules = rows.Select(r => new
        {
            r.Id,
            r.Pattern,
            matchType = r.MatchType.ToString(),
            action = r.Action.ToString(),
            scope = r.Scope.ToString(),
            r.DeviceId,
            r.UserId,
            r.CreatedByUserId,
            canDelete = CanUserDeleteRule(r, user, isAdmin, myDeviceIds),
            r.PresetKey,
            r.ExpiresAtUtc,
            r.Note,
            r.IsEnabled,
            r.CreatedAtUtc
        });

        return Ok(rules);
    }

    [HttpPost("rules")]
    public async Task<IActionResult> CreateRule([FromBody] CreateRuleRequest req, CancellationToken ct)
    {
        var (userId, isAdmin) = GetCaller();
        if (userId is null) return Unauthorized();

        var user = await db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == userId.Value, ct);
        if (user is null || !user.IsActive) return Unauthorized();

        if (!Enum.IsDefined(req.MatchType) || !Enum.IsDefined(req.Action) || !Enum.IsDefined(req.Scope))
            return BadRequest(new { error = "Invalid matchType, action, or scope." });

        var pattern = PolicyEvaluator.NormalizeDomain(req.Pattern);
        if (string.IsNullOrWhiteSpace(pattern) || pattern.Length > 255)
            return BadRequest(new { error = "A valid domain pattern (1-255 characters) is required." });

        var note = string.IsNullOrWhiteSpace(req.Note) ? null : req.Note.Trim();
        if (note?.Length > 255)
            return BadRequest(new { error = "Note must be 255 characters or fewer." });

        int? durationMinutes = req.DurationMinutes is > 0
            ? Math.Clamp(req.DurationMinutes.Value, 1, MaxDurationMinutes)
            : null;

        // Standard users cannot create Global rules
        if (!isAdmin && req.Scope is RuleScope.GlobalHardBlock or RuleScope.GlobalHardAllow)
            return Forbid();

        // Check device ownership if Device-scoped
        Device? targetDevice = null;
        if (req.Scope == RuleScope.Device)
        {
            if (!req.DeviceId.HasValue)
                return BadRequest(new { error = "deviceId is required for Device-scoped rules." });

            targetDevice = await db.Devices.AsNoTracking().FirstOrDefaultAsync(d => d.Id == req.DeviceId.Value, ct);
            if (targetDevice is null)
                return NotFound(new { error = "Target device not found." });

            if (!isAdmin && targetDevice.OwnerUserId != user.Id)
                return Forbid();
        }

        var now = DateTime.UtcNow;

        // Hierarchical guard: standard users cannot Allow a domain that Admin has Hard-Blocked or a DoH canary domain
        if (!isAdmin && req.Action == RuleAction.Allow)
        {
            var snapshot = policyCache.GetSnapshot();
            if (PolicyEvaluator.IsHardBlocked(snapshot, pattern, now, out var blockedRule))
            {
                return StatusCode(StatusCodes.Status403Forbidden, new
                {
                    error = $"Domain '{pattern}' is hard-blocked by Admin rule '{blockedRule?.NormalizedPattern}'."
                });
            }

            if (PolicyEvaluator.IsDoHCanary(pattern))
            {
                return StatusCode(StatusCodes.Status403Forbidden, new
                {
                    error = $"Domain '{pattern}' is a protected DoH canary/bypass domain and cannot be allowed by standard users."
                });
            }
        }

        // Request-Only user requesting Allow -> create ApprovalRequest (202 Accepted)
        if (!isAdmin && !user.CanSelfApprove && req.Action == RuleAction.Allow)
        {
            var reqDeviceId = targetDevice?.Id
                ?? await db.Devices.AsNoTracking().Where(d => d.OwnerUserId == user.Id).Select(d => d.Id).FirstOrDefaultAsync(ct);

            if (reqDeviceId == Guid.Empty)
                return BadRequest(new { error = "Register a device before requesting domain access." });

            var approval = new ApprovalRequest
            {
                DeviceId = reqDeviceId,
                RequestedByUserId = user.Id,
                Domain = pattern,
                SuggestedMatchType = req.MatchType,
                SuggestedDurationMinutes = durationMinutes,
                Status = ApprovalRequestStatus.Pending,
                CreatedAtUtc = now
            };
            db.ApprovalRequests.Add(approval);
            await db.SaveChangesAsync(ct);

            await eventBus.PublishAsync(new RealtimeEvent(
                "request.updated",
                now,
                approval.DeviceId,
                user.Id,
                new { requestId = approval.Id, status = approval.Status.ToString(), domain = approval.Domain, deviceId = approval.DeviceId }), ct);

            return StatusCode(StatusCodes.Status202Accepted, new
            {
                requestId = approval.Id,
                status = approval.Status.ToString(),
                domain = approval.Domain,
                deviceId = approval.DeviceId
            });
        }

        var rule = new DnsRule
        {
            Pattern = pattern,
            MatchType = req.MatchType,
            Action = req.Action,
            Scope = req.Scope,
            DeviceId = req.Scope == RuleScope.Device ? req.DeviceId : null,
            UserId = req.Scope == RuleScope.User ? user.Id : null,
            ExpiresAtUtc = durationMinutes.HasValue ? now.AddMinutes(durationMinutes.Value) : null,
            CreatedByUserId = user.Id,
            Note = note,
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
            rule.UserId ?? targetDevice?.OwnerUserId ?? user.Id,
            new { action = "added", ruleId = rule.Id, pattern = rule.Pattern, scope = rule.Scope.ToString(), deviceId = rule.DeviceId }), ct);

        return StatusCode(StatusCodes.Status201Created, new
        {
            rule.Id,
            rule.Pattern,
            matchType = rule.MatchType.ToString(),
            action = rule.Action.ToString(),
            scope = rule.Scope.ToString(),
            rule.DeviceId,
            rule.UserId,
            rule.CreatedByUserId,
            canDelete = isAdmin || (rule.Action != RuleAction.Deny || user.CanSelfApprove),
            rule.ExpiresAtUtc
        });
    }

    [HttpDelete("rules/{id:guid}")]
    public async Task<IActionResult> DeleteRule(Guid id, CancellationToken ct)
    {
        var (userId, isAdmin) = GetCaller();
        if (userId is null) return Unauthorized();

        var user = await db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == userId.Value, ct);
        if (user is null || !user.IsActive) return Unauthorized();

        var rule = await db.DnsRules.FirstOrDefaultAsync(r => r.Id == id, ct);
        if (rule is null) return NotFound();

        if (!isAdmin)
        {
            var myDeviceIds = (await db.Devices.AsNoTracking()
                .Where(d => d.OwnerUserId == userId.Value)
                .Select(d => d.Id)
                .ToListAsync(ct)).ToHashSet();

            if (!CanUserDeleteRule(rule, user, isAdmin: false, myDeviceIds))
                return Forbid();
        }

        db.DnsRules.Remove(rule);
        await db.SaveChangesAsync(ct);
        await policyCache.ReloadAsync(ct);

        await eventBus.PublishAsync(new RealtimeEvent(
            "rule.changed",
            DateTime.UtcNow,
            rule.DeviceId,
            rule.UserId ?? userId,
            new { action = "deleted", ruleId = rule.Id, pattern = rule.Pattern, scope = rule.Scope.ToString(), deviceId = rule.DeviceId }), ct);

        return NoContent();
    }

    [HttpGet("presets")]
    public IActionResult ListPresets() =>
        Ok(BuiltInServicePresets.All.Select(p => new
        {
            p.Key,
            p.DisplayName,
            p.Category,
            p.Description,
            p.Domains
        }));

    [HttpPost("presets/{key}/toggle")]
    public async Task<IActionResult> TogglePreset(string key, [FromBody] TogglePresetRequest req, CancellationToken ct)
    {
        var (userId, isAdmin) = GetCaller();
        if (userId is null) return Unauthorized();

        if (!Enum.IsDefined(req.Scope))
            return BadRequest(new { error = "Invalid scope." });

        var preset = BuiltInServicePresets.Find(key);
        if (preset is null) return NotFound(new { error = "Preset not found." });

        var user = await db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == userId.Value, ct);
        if (user is null || !user.IsActive) return Unauthorized();

        if (!isAdmin && req.Scope is RuleScope.GlobalHardBlock or RuleScope.GlobalHardAllow)
            return Forbid();

        if (!isAdmin && !user.CanSelfApprove)
            return StatusCode(StatusCodes.Status403Forbidden, new { error = "Your account requires Admin approval to modify presets." });

        int? durationMinutes = req.DurationMinutes is > 0
            ? Math.Clamp(req.DurationMinutes.Value, 1, MaxDurationMinutes)
            : null;

        if (req.Scope == RuleScope.Device)
        {
            if (!req.DeviceId.HasValue) return BadRequest(new { error = "deviceId is required for Device scope." });
            var dev = await db.Devices.AsNoTracking().FirstOrDefaultAsync(d => d.Id == req.DeviceId.Value, ct);
            if (dev is null) return NotFound();
            if (!isAdmin && dev.OwnerUserId != user.Id) return Forbid();
        }

        var existingQuery = db.DnsRules.Where(r => r.PresetKey == preset.Key && r.Scope == req.Scope);
        if (req.Scope == RuleScope.Device) existingQuery = existingQuery.Where(r => r.DeviceId == req.DeviceId);
        if (req.Scope == RuleScope.User) existingQuery = existingQuery.Where(r => r.UserId == user.Id);
        if (!isAdmin) existingQuery = existingQuery.Where(r => r.CreatedByUserId == user.Id);

        var existing = await existingQuery.ToListAsync(ct);
        db.DnsRules.RemoveRange(existing);

        var now = DateTime.UtcNow;
        var addedDomains = new List<string>();
        if (req.Enabled)
        {
            var snapshot = policyCache.GetSnapshot();
            foreach (var domain in preset.Domains)
            {
                var norm = PolicyEvaluator.NormalizeDomain(domain);
                if (!isAdmin && (PolicyEvaluator.IsHardBlocked(snapshot, norm, now, out _) || PolicyEvaluator.IsDoHCanary(norm)))
                    continue;

                db.DnsRules.Add(new DnsRule
                {
                    Pattern = norm,
                    MatchType = DomainMatchType.Wildcard,
                    Action = RuleAction.Allow,
                    Scope = req.Scope,
                    DeviceId = req.Scope == RuleScope.Device ? req.DeviceId : null,
                    UserId = req.Scope == RuleScope.User ? user.Id : null,
                    PresetKey = preset.Key,
                    ExpiresAtUtc = durationMinutes.HasValue ? now.AddMinutes(durationMinutes.Value) : null,
                    CreatedByUserId = user.Id,
                    Note = $"Preset: {preset.DisplayName}",
                    IsEnabled = true,
                    CreatedAtUtc = now
                });
                addedDomains.Add(norm);
            }
        }

        await db.SaveChangesAsync(ct);
        await policyCache.ReloadAsync(ct);

        await eventBus.PublishAsync(new RealtimeEvent(
            "rule.changed",
            now,
            req.DeviceId,
            user.Id,
            new { action = "preset_toggled", presetKey = preset.Key, enabled = req.Enabled, scope = req.Scope.ToString(), deviceId = req.DeviceId }), ct);

        return Ok(new { preset = preset.Key, enabled = req.Enabled, count = addedDomains.Count, domains = addedDomains });
    }

    private static bool CanUserDeleteRule(DnsRule rule, AppUser user, bool isAdmin, HashSet<Guid> ownedDeviceIds)
    {
        if (isAdmin) return true;
        if (rule.Scope is RuleScope.GlobalHardBlock or RuleScope.GlobalHardAllow) return false;
        if (rule.CreatedByUserId != user.Id) return false;
        if (rule.Action == RuleAction.Deny && !user.CanSelfApprove) return false;
        if (rule.Scope == RuleScope.Device && (!rule.DeviceId.HasValue || !ownedDeviceIds.Contains(rule.DeviceId.Value)))
            return false;
        return true;
    }

    private (Guid? UserId, bool IsAdmin) GetCaller()
    {
        var str = User.FindFirstValue(ClaimTypes.NameIdentifier);
        return (Guid.TryParse(str, out var id) ? id : null, User.IsInRole(nameof(UserRole.Admin)));
    }
}
