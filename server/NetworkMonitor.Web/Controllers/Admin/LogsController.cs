using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using NetworkMonitor.Core.Domain;
using NetworkMonitor.Infrastructure.Data;

namespace NetworkMonitor.Web.Controllers.Admin;

[Authorize(AuthenticationSchemes = "AdminCookie", Roles = "Admin")]
public sealed class LogsController(AppDbContext db) : Controller
{
    public async Task<IActionResult> Index(
        string? search,
        RuleAction? action,
        Guid? deviceId,
        int page = 1,
        CancellationToken ct = default)
    {
        const int pageSize = 50;
        page = Math.Max(1, page);

        var query = db.DnsQueryLogs.AsNoTracking();
        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim().ToLowerInvariant();
            query = query.Where(l => l.Domain.Contains(term) || l.ClientIp.Contains(term));
        }
        if (action.HasValue)
            query = query.Where(l => l.ActionTaken == action.Value);
        if (deviceId.HasValue)
            query = query.Where(l => l.DeviceId == deviceId.Value);

        var total = await query.CountAsync(ct);
        var logs = await query
            .OrderByDescending(l => l.TimestampUtc)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .ToListAsync(ct);

        ViewData["Search"] = search;
        ViewData["Action"] = action;
        ViewData["DeviceId"] = deviceId;
        ViewData["Page"] = page;
        ViewData["TotalPages"] = Math.Max(1, (int)Math.Ceiling(total / (double)pageSize));
        ViewData["TotalCount"] = total;
        ViewData["Devices"] = await db.Devices.AsNoTracking().OrderBy(d => d.Name).ToListAsync(ct);

        return View(logs);
    }
}
