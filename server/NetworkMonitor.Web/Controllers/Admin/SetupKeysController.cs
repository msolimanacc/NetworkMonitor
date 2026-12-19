using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using NetworkMonitor.Core.Domain;
using NetworkMonitor.Core.Policy;
using NetworkMonitor.Infrastructure.Auth;
using NetworkMonitor.Infrastructure.Data;

namespace NetworkMonitor.Web.Controllers.Admin;

[Authorize(AuthenticationSchemes = "AdminCookie", Roles = "Admin")]
public sealed class SetupKeysController(
    AppDbContext db,
    SetupKeyService setupKeyService,
    IConfiguration configuration) : Controller
{
    public async Task<IActionResult> Index(CancellationToken ct)
    {
        var keys = await db.SetupKeys
            .AsNoTracking()
            .OrderByDescending(k => k.CreatedAtUtc)
            .ToListAsync(ct);

        ViewData["ServerPresets"] = BuiltInServicePresets.All.Where(p => p.Category == "Server").ToList();
        return View(keys);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Create(
        string name,
        bool isReusable,
        int? maxUses,
        int? expiresInDays,
        DeviceOverrideMode defaultOverrideMode,
        string[]? autoPresets,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            TempData["Error"] = "Setup key name is required.";
            return RedirectToAction(nameof(Index));
        }

        Guid? adminId = Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var id) ? id : null;
        DateTime? expiresAt = expiresInDays is > 0 ? DateTime.UtcNow.AddDays(expiresInDays.Value) : null;

        var created = setupKeyService.CreateSetupKey(
            name,
            isReusable,
            maxUses,
            expiresAt,
            defaultOverrideMode,
            autoPresets ?? [],
            adminId);

        db.SetupKeys.Add(created.Entity);
        await db.SaveChangesAsync(ct);

        var configuredUrl = configuration["Server:PublicUrl"];
        TempData["NewSetupKey"] = created.RawKey;
        TempData["NewSetupKeyName"] = created.Entity.Name;
        TempData["ServerUrl"] = !string.IsNullOrWhiteSpace(configuredUrl)
            ? configuredUrl.Trim().TrimEnd('/')
            : $"{Request.Scheme}://{Request.Host}";
        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Revoke(Guid id, CancellationToken ct)
    {
        var key = await db.SetupKeys.FindAsync([id], ct);
        if (key is null) return NotFound();

        key.IsRevoked = true;
        await db.SaveChangesAsync(ct);

        TempData["Success"] = $"Revoked setup key '{key.Name}'.";
        return RedirectToAction(nameof(Index));
    }
}
