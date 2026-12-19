using System.Security.Claims;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using NetworkMonitor.Infrastructure.Auth;
using NetworkMonitor.Infrastructure.Data;

namespace NetworkMonitor.Web.Controllers.Api;

public sealed record LoginRequest(string Username, string Password, string? DeviceName);
public sealed record RefreshRequest(string RefreshToken, string? DeviceName);
public sealed record LogoutRequest(string? RefreshToken);

[ApiController]
[Route("api/v1/auth")]
public sealed class AuthApiController(
    AppDbContext db,
    IPasswordService passwordService,
    IJwtTokenService jwtService) : ControllerBase
{
    [HttpPost("login")]
    public async Task<IActionResult> Login([FromBody] LoginRequest req, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(req.Username) || string.IsNullOrWhiteSpace(req.Password))
            return BadRequest(new { error = "Username and password are required." });

        var username = req.Username.Trim();
        var user = await db.Users.FirstOrDefaultAsync(u => u.Username == username, ct);
        if (user is null || !user.IsActive || !passwordService.VerifyPassword(user, req.Password))
            return Unauthorized(new { error = "Invalid username or password." });

        var pair = await jwtService.IssueTokenPairAsync(user, req.DeviceName, db, ct);
        return Ok(new
        {
            accessToken = pair.AccessToken,
            expiresInSeconds = pair.ExpiresInSeconds,
            refreshToken = pair.RefreshToken,
            user = new
            {
                id = user.Id,
                username = user.Username,
                role = user.Role.ToString(),
                canSelfApprove = user.CanSelfApprove
            }
        });
    }

    [HttpPost("refresh")]
    public async Task<IActionResult> Refresh([FromBody] RefreshRequest req, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(req.RefreshToken))
            return BadRequest(new { error = "Refresh token is required." });

        var hash = TokenCrypto.Sha256Hex(req.RefreshToken.Trim());
        var now = DateTime.UtcNow;
        var existing = await db.RefreshTokens
            .Include(t => t.User)
            .FirstOrDefaultAsync(t => t.TokenHash == hash, ct);

        if (existing?.User is null || !existing.User.IsActive || !existing.IsActive(now))
            return Unauthorized(new { error = "Invalid or expired refresh token." });

        // Rotate refresh token
        existing.RevokedAtUtc = now;
        await db.SaveChangesAsync(ct);

        var pair = await jwtService.IssueTokenPairAsync(existing.User, req.DeviceName ?? existing.DeviceName, db, ct);
        return Ok(new
        {
            accessToken = pair.AccessToken,
            expiresInSeconds = pair.ExpiresInSeconds,
            refreshToken = pair.RefreshToken,
            user = new
            {
                id = existing.User.Id,
                username = existing.User.Username,
                role = existing.User.Role.ToString(),
                canSelfApprove = existing.User.CanSelfApprove
            }
        });
    }

    [HttpPost("logout")]
    public async Task<IActionResult> Logout([FromBody] LogoutRequest req, CancellationToken ct)
    {
        if (!string.IsNullOrWhiteSpace(req.RefreshToken))
        {
            var hash = TokenCrypto.Sha256Hex(req.RefreshToken.Trim());
            var token = await db.RefreshTokens.FirstOrDefaultAsync(t => t.TokenHash == hash && t.RevokedAtUtc == null, ct);
            if (token is not null)
            {
                token.RevokedAtUtc = DateTime.UtcNow;
                await db.SaveChangesAsync(ct);
            }
        }
        return NoContent();
    }

    [Authorize(AuthenticationSchemes = JwtBearerDefaults.AuthenticationScheme)]
    [HttpGet("me")]
    public async Task<IActionResult> Me(CancellationToken ct)
    {
        var userIdStr = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (!Guid.TryParse(userIdStr, out var userId))
            return Unauthorized();

        var user = await db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == userId, ct);
        if (user is null) return NotFound();

        return Ok(new
        {
            id = user.Id,
            username = user.Username,
            role = user.Role.ToString(),
            canSelfApprove = user.CanSelfApprove,
            isActive = user.IsActive
        });
    }
}
