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
    private const int MaxDurationMinutes = 525_600;
    private static readonly SemaphoreSlim NonRelationalReviewLock = new(1, 1);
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
        bool isRelational = db.Database.IsRelational();
        if (!isRelational)
            await NonRelationalReviewLock.WaitAsync(ct);

        ApprovalRequest? req;
        var now = DateTime.UtcNow;
        try
        {
            await using var tx = isRelational ? await db.Database.BeginTransactionAsync(ct) : null;

            req = await db.ApprovalRequests.FirstOrDefaultAsync(r => r.Id == id, ct);
            if (req is null) return NotFound();

            Guid? adminId = Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var aid) ? aid : null;
            var newStatus = approve ? ApprovalRequestStatus.Approved : ApprovalRequestStatus.Denied;
            var cleanNote = string.IsNullOrWhiteSpace(note) ? null : note.Trim();
            if (cleanNote?.Length > 255) cleanNote = cleanNote[..255];

            if (isRelational)
            {
                int updated = await db.ApprovalRequests
                    .Where(r => r.Id == id && r.Status == ApprovalRequestStatus.Pending)
                    .ExecuteUpdateAsync(s => s
                        .SetProperty(r => r.Status, newStatus)
                        .SetProperty(r => r.ReviewedByUserId, adminId)
                        .SetProperty(r => r.ReviewNote, cleanNote)
                        .SetProperty(r => r.ReviewedAtUtc, now), ct);

                if (updated != 1)
                {
                    TempData["Error"] = "This request has already been reviewed.";
                    return RedirectToAction(nameof(Index));
                }
                req.Status = newStatus;
            }
            else
            {
                if (req.Status != ApprovalRequestStatus.Pending)
                {
                    TempData["Error"] = "This request has already been reviewed.";
                    return RedirectToAction(nameof(Index));
                }
                req.Status = newStatus;
                req.ReviewedByUserId = adminId;
                req.ReviewNote = cleanNote;
                req.ReviewedAtUtc = now;
            }

            if (approve)
            {
                var rawMinutes = durationMinutes ?? req.SuggestedDurationMinutes;
                int? effectiveMinutes = rawMinutes is > 0 ? Math.Clamp(rawMinutes.Value, 1, MaxDurationMinutes) : null;
                db.DnsRules.Add(new DnsRule
                {
                    Pattern = req.Domain,
                    MatchType = req.SuggestedMatchType,
                    Action = RuleAction.Allow,
                    Scope = RuleScope.Device,
                    DeviceId = req.DeviceId,
                    ExpiresAtUtc = effectiveMinutes.HasValue ? now.AddMinutes(effectiveMinutes.Value) : null,
                    CreatedByUserId = adminId,
                    Note = "Approved request from user",
                    IsEnabled = true,
                    CreatedAtUtc = now
                });
            }

            await db.SaveChangesAsync(ct);
            if (tx is not null)
                await tx.CommitAsync(ct);
        }
        finally
        {
            if (!isRelational)
                NonRelationalReviewLock.Release();
        }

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
