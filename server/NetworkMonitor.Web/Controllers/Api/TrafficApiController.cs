using System.Security.Claims;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using NetworkMonitor.Core.Domain;
using NetworkMonitor.Infrastructure.Data;

namespace NetworkMonitor.Web.Controllers.Api;

[ApiController]
[Route("api/v1/traffic")]
[Authorize(AuthenticationSchemes = JwtBearerDefaults.AuthenticationScheme)]
public sealed class TrafficApiController(AppDbContext db) : ControllerBase
{
    [HttpGet("recent")]
    public async Task<IActionResult> Recent(
        [FromQuery] Guid? deviceId,
        [FromQuery] RuleAction? action,
        [FromQuery] int limit = 100,
        CancellationToken ct = default)
    {
        var userIdStr = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (!Guid.TryParse(userIdStr, out var userId)) return Unauthorized();
        bool isAdmin = User.IsInRole(nameof(UserRole.Admin));

        if (action.HasValue && !Enum.IsDefined(action.Value))
            return BadRequest(new { error = "Invalid action filter." });

        limit = Math.Clamp(limit, 1, 500);

        var query = db.DnsQueryLogs.AsNoTracking();

        if (!isAdmin)
        {
            var myDeviceIds = await db.Devices.AsNoTracking()
                .Where(d => d.OwnerUserId == userId)
                .Select(d => d.Id)
                .ToListAsync(ct);

            if (deviceId.HasValue && !myDeviceIds.Contains(deviceId.Value))
                return Forbid();

            query = query.Where(l => l.DeviceId.HasValue && myDeviceIds.Contains(l.DeviceId.Value));
        }

        if (deviceId.HasValue)
            query = query.Where(l => l.DeviceId == deviceId.Value);

        if (action.HasValue)
            query = query.Where(l => l.ActionTaken == action.Value);

        var logs = await query
            .OrderByDescending(l => l.TimestampUtc)
            .Take(limit)
            .Select(l => new
            {
                l.Id,
                l.TimestampUtc,
                l.ClientIp,
                l.DeviceId,
                l.Domain,
                l.QueryType,
                actionTaken = l.ActionTaken.ToString(),
                l.Reason,
                l.MatchedRuleId,
                l.LatencyMs
            })
            .ToListAsync(ct);

        return Ok(logs);
    }
}
