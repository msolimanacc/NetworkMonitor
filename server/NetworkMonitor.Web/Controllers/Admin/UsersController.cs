using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using NetworkMonitor.Core.Domain;
using NetworkMonitor.Infrastructure.Auth;
using NetworkMonitor.Infrastructure.Data;

namespace NetworkMonitor.Web.Controllers.Admin;

[Authorize(AuthenticationSchemes = "AdminCookie", Roles = "Admin")]
public sealed class UsersController(
    AppDbContext db,
    IPasswordService passwordService) : Controller
{
    public async Task<IActionResult> Index(CancellationToken ct)
    {
        var users = await db.Users
            .Include(u => u.Devices)
            .AsNoTracking()
            .OrderBy(u => u.Username)
            .ToListAsync(ct);
        return View(users);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Create(string username, string password, UserRole role, bool canSelfApprove, CancellationToken ct)
    {
        var trimmed = (username ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(trimmed) || string.IsNullOrWhiteSpace(password))
        {
            TempData["Error"] = "Username and password are required.";
            return RedirectToAction(nameof(Index));
        }

        if (await db.Users.AnyAsync(u => u.Username == trimmed, ct))
        {
            TempData["Error"] = $"Username '{trimmed}' already exists.";
            return RedirectToAction(nameof(Index));
        }

        var user = new AppUser
        {
            Username = trimmed,
            Role = role,
            CanSelfApprove = role == UserRole.Admin || canSelfApprove,
            IsActive = true,
            CreatedAtUtc = DateTime.UtcNow
        };
        user.PasswordHash = passwordService.HashPassword(user, password);

        db.Users.Add(user);
        await db.SaveChangesAsync(ct);

        TempData["Success"] = $"Created user '{trimmed}'.";
        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> ToggleSelfApprove(Guid id, CancellationToken ct)
    {
        var user = await db.Users.FindAsync([id], ct);
        if (user is null) return NotFound();

        user.CanSelfApprove = !user.CanSelfApprove;
        await db.SaveChangesAsync(ct);

        TempData["Success"] = $"{user.Username}: CanSelfApprove = {user.CanSelfApprove}.";
        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> RevokeSessions(Guid id, CancellationToken ct)
    {
        var now = DateTime.UtcNow;
        var tokens = await db.RefreshTokens.Where(t => t.UserId == id && t.RevokedAtUtc == null).ToListAsync(ct);
        foreach (var t in tokens) t.RevokedAtUtc = now;
        await db.SaveChangesAsync(ct);

        TempData["Success"] = $"Revoked {tokens.Count} active session token(s).";
        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> ResetPassword(Guid id, string newPassword, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(newPassword))
        {
            TempData["Error"] = "Password cannot be empty.";
            return RedirectToAction(nameof(Index));
        }
        var user = await db.Users.FindAsync([id], ct);
        if (user is null) return NotFound();

        user.PasswordHash = passwordService.HashPassword(user, newPassword);
        await db.SaveChangesAsync(ct);

        TempData["Success"] = $"Password reset for '{user.Username}'.";
        return RedirectToAction(nameof(Index));
    }
}
