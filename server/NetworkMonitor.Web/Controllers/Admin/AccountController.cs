using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using NetworkMonitor.Core.Domain;
using NetworkMonitor.Infrastructure.Auth;
using NetworkMonitor.Infrastructure.Data;

namespace NetworkMonitor.Web.Controllers.Admin;

public sealed class AccountController(
    AppDbContext db,
    IPasswordService passwordService) : Controller
{
    [HttpGet]
    public IActionResult Login(string? returnUrl = null)
    {
        if (User.Identity?.IsAuthenticated == true && User.IsInRole(nameof(UserRole.Admin)))
            return RedirectToAction("Index", "Dashboard");

        ViewData["ReturnUrl"] = returnUrl;
        return View();
    }

    [EnableRateLimiting("auth")]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Login(string username, string password, string? returnUrl = null, CancellationToken ct = default)
    {
        var trimmed = (username ?? string.Empty).Trim();
        var user = await db.Users.FirstOrDefaultAsync(u => u.Username == trimmed, ct);

        if (user is null || !user.IsActive || !passwordService.VerifyPassword(user, password ?? string.Empty))
        {
            ViewData["Error"] = "Invalid username or password.";
            ViewData["ReturnUrl"] = returnUrl;
            return View();
        }

        if (user.Role != UserRole.Admin)
        {
            ViewData["Error"] = "The web portal is for Administrators only. Please use the NetworkMonitor desktop or mobile app to manage your devices.";
            ViewData["ReturnUrl"] = returnUrl;
            return View();
        }

        var claims = new[]
        {
            new Claim(ClaimTypes.NameIdentifier, user.Id.ToString()),
            new Claim(ClaimTypes.Name, user.Username),
            new Claim(ClaimTypes.Role, user.Role.ToString())
        };
        var identity = new ClaimsIdentity(claims, "AdminCookie");
        await HttpContext.SignInAsync("AdminCookie", new ClaimsPrincipal(identity));

        if (!string.IsNullOrWhiteSpace(returnUrl) && Url.IsLocalUrl(returnUrl))
            return Redirect(returnUrl);

        return RedirectToAction("Index", "Dashboard");
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Logout()
    {
        await HttpContext.SignOutAsync("AdminCookie");
        return RedirectToAction(nameof(Login));
    }

    [HttpGet]
    public IActionResult AccessDenied() => View();
}
