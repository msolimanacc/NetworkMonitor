using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using NetworkMonitor.Core.Domain;
using NetworkMonitor.Core.Realtime;
using NetworkMonitor.Infrastructure.Data;
using NetworkMonitor.Infrastructure.Policy;

namespace NetworkMonitor.Web.Controllers.Admin;

[Authorize(AuthenticationSchemes = "AdminCookie", Roles = "Admin")]
public sealed class RequestsController(
    AppDbContext db,
    IPolicyCache policyCache,
    IRealtimeEventBus eventBus) : Controller
{
    public async Task<IActionResult> Index(CancellationToken ct)
    {
        var requests = await db.ApprovalRequests
            .Include(r => r.Device)
            .Include(r => r.RequestedByUser)
            .AsNoTracking()
            .OrderBy(r => r.Status)
            .ThenByDescending(r => r.CreatedAtUtc)
            .Take(100)
            .ToListAsync(ct);

        return View(requests);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Review(Guid id, bool approve, int? durationMinutes, string? note, CancellationToken ct)
    {
        var req = await db.ApprovalRequests.FirstOrDefaultAsync(r => r.Id == id, ct);
        if (req is null) return NotFound();

        Guid? adminId = Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var aid) ? aid : null;
        var now = DateTime.UtcNow;

        req.Status = approve ? ApprovalRequestStatus.Approved : ApprovalRequestStatus.Denied;
        req.ReviewedByUserId = adminId;
        req.ReviewNote = note?.Trim();
        req.ReviewedAtUtc = now;

        if (approve)
        {
            var effectiveMinutes = durationMinutes ?? req.SuggestedDurationMinutes;
            db.DnsRules.Add(new DnsRule
            {
                Pattern = req.Domain,
                MatchType = req.SuggestedMatchType,
                Action = RuleAction.Allow,
                Scope = RuleScope.Device,
                DeviceId = req.DeviceId,
                ExpiresAtUtc = effectiveMinutes is > 0 ? now.AddMinutes(effectiveMinutes.Value) : null,
                CreatedByUserId = adminId,
                Note = $"Approved request from user",
                IsEnabled = true,
                CreatedAtUtc = now
            });
        }

        await db.SaveChangesAsync(ct);
        await policyCache.ReloadAsync(ct);

        await eventBus.PublishAsync(new RealtimeEvent(
            "request.updated",
            now,
            req.DeviceId,
            req.RequestedByUserId,
            new { requestId = req.Id, status = req.Status.ToString(), domain = req.Domain, deviceId = req.DeviceId }), ct);

        TempData["Success"] = $"{(approve ? "Approved" : "Denied")} request for '{req.Domain}'.";
        return RedirectToAction(nameof(Index));
    }
}
