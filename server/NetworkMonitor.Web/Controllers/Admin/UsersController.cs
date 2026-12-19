using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using NetworkMonitor.Core.Domain;
using NetworkMonitor.Infrastructure.Auth;
using NetworkMonitor.Infrastructure.Data;
using NetworkMonitor.Web.Realtime;

namespace NetworkMonitor.Web.Controllers.Admin;

[Authorize(AuthenticationSchemes = "AdminCookie", Roles = "Admin")]
public sealed class UsersController(
    AppDbContext db,
    IPasswordService passwordService,
    WebSocketHub wsHub) : Controller
{
    private const int MinPasswordLength = 10;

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
        if (string.IsNullOrWhiteSpace(trimmed) || trimmed.Length > 64)
        {
            TempData["Error"] = "Username is required (1-64 characters).";
            return RedirectToAction(nameof(Index));
        }

        if (string.IsNullOrEmpty(password) || password.Length < MinPasswordLength)
        {
            TempData["Error"] = $"Password must be at least {MinPasswordLength} characters long.";
            return RedirectToAction(nameof(Index));
        }

        if (!Enum.IsDefined(role))
        {
            TempData["Error"] = "Invalid user role.";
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
    public async Task<IActionResult> ToggleActive(Guid id, CancellationToken ct)
    {
        var user = await db.Users.FindAsync([id], ct);
        if (user is null) return NotFound();

        user.IsActive = !user.IsActive;
        if (!user.IsActive)
        {
            var now = DateTime.UtcNow;
            var tokens = await db.RefreshTokens.Where(t => t.UserId == id && t.RevokedAtUtc == null).ToListAsync(ct);
            foreach (var t in tokens) t.RevokedAtUtc = now;
        }
        await db.SaveChangesAsync(ct);

        if (!user.IsActive)
            await wsHub.DisconnectUserAsync(id);

        TempData["Success"] = $"{user.Username}: IsActive = {user.IsActive}.";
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
        await wsHub.DisconnectUserAsync(id);

        TempData["Success"] = $"Revoked {tokens.Count} active session token(s).";
        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> ResetPassword(Guid id, string newPassword, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(newPassword) || newPassword.Length < MinPasswordLength)
        {
            TempData["Error"] = $"Password must be at least {MinPasswordLength} characters long.";
            return RedirectToAction(nameof(Index));
        }
        var user = await db.Users.FindAsync([id], ct);
        if (user is null) return NotFound();

        user.PasswordHash = passwordService.HashPassword(user, newPassword);

        // Revoke all active refresh tokens and disconnect live WebSockets on password reset
        var now = DateTime.UtcNow;
        var tokens = await db.RefreshTokens.Where(t => t.UserId == id && t.RevokedAtUtc == null).ToListAsync(ct);
        foreach (var t in tokens) t.RevokedAtUtc = now;

        await db.SaveChangesAsync(ct);
        await wsHub.DisconnectUserAsync(id);

        TempData["Success"] = $"Password reset and {tokens.Count} session(s) revoked for '{user.Username}'.";
        return RedirectToAction(nameof(Index));
    }
}
