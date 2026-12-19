using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.IdentityModel.Tokens;
using NetworkMonitor.Core.Domain;
using NetworkMonitor.Core.Policy;
using NetworkMonitor.Infrastructure.Data;

namespace NetworkMonitor.Infrastructure.Auth;

public interface IPasswordService
{
    string HashPassword(AppUser user, string plainPassword);
    bool VerifyPassword(AppUser user, string plainPassword);
}

public sealed class PasswordService : IPasswordService
{
    private readonly PasswordHasher<AppUser> _hasher = new();

    public string HashPassword(AppUser user, string plainPassword) =>
        _hasher.HashPassword(user, plainPassword);

    public bool VerifyPassword(AppUser user, string plainPassword) =>
        _hasher.VerifyHashedPassword(user, user.PasswordHash, plainPassword) != PasswordVerificationResult.Failed;
}

public static class TokenCrypto
{
    public static string Sha256Hex(string raw)
    {
        byte[] bytes = SHA256.HashData(Encoding.UTF8.GetBytes(raw));
        return Convert.ToHexStringLower(bytes);
    }

    public static string GenerateSecureToken(string prefix, int byteLength = 32)
    {
        byte[] bytes = RandomNumberGenerator.GetBytes(byteLength);
        return prefix + Convert.ToBase64String(bytes).Replace('+', '-').Replace('/', '_').TrimEnd('=');
    }
}

public sealed record IssuedTokenPair(string AccessToken, int ExpiresInSeconds, string RefreshToken);

public interface IJwtTokenService
{
    string GetSigningKey();
    string GetIssuer();
    string GetAudience();
    Task<IssuedTokenPair> IssueTokenPairAsync(AppUser user, string? deviceName, AppDbContext db, CancellationToken ct = default);
    ClaimsPrincipal? ValidateAccessToken(string token);
}

public sealed class JwtTokenService(IConfiguration configuration) : IJwtTokenService
{
    private readonly string _signingKey = ResolveSigningKey(configuration);
    private readonly string _issuer = configuration["Jwt:Issuer"] ?? "NetworkMonitor";
    private readonly string _audience = configuration["Jwt:Audience"] ?? "NetworkMonitorClients";
    private readonly int _accessMinutes = int.TryParse(configuration["Jwt:AccessTokenMinutes"], out var m) && m > 0 ? m : 15;
    private readonly int _refreshDays = int.TryParse(configuration["Jwt:RefreshTokenDays"], out var d) && d > 0 ? d : 30;

    public string GetSigningKey() => _signingKey;
    public string GetIssuer() => _issuer;
    public string GetAudience() => _audience;

    public async Task<IssuedTokenPair> IssueTokenPairAsync(AppUser user, string? deviceName, AppDbContext db, CancellationToken ct = default)
    {
        var now = DateTime.UtcNow;
        var key = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(_signingKey));
        var creds = new SigningCredentials(key, SecurityAlgorithms.HmacSha256);

        var claims = new[]
        {
            new Claim(JwtRegisteredClaimNames.Sub, user.Id.ToString()),
            new Claim(ClaimTypes.NameIdentifier, user.Id.ToString()),
            new Claim(ClaimTypes.Name, user.Username),
            new Claim(ClaimTypes.Role, user.Role.ToString()),
            new Claim("can_self_approve", user.CanSelfApprove ? "true" : "false"),
            new Claim(JwtRegisteredClaimNames.Jti, Guid.NewGuid().ToString("N"))
        };

        var jwt = new JwtSecurityToken(
            issuer: _issuer,
            audience: _audience,
            claims: claims,
            notBefore: now,
            expires: now.AddMinutes(_accessMinutes),
            signingCredentials: creds);

        string accessToken = new JwtSecurityTokenHandler().WriteToken(jwt);
        string rawRefresh = TokenCrypto.GenerateSecureToken("nm_rt_", 32);

        db.RefreshTokens.Add(new RefreshToken
        {
            UserId = user.Id,
            TokenHash = TokenCrypto.Sha256Hex(rawRefresh),
            DeviceName = deviceName,
            CreatedAtUtc = now,
            ExpiresAtUtc = now.AddDays(_refreshDays)
        });
        await db.SaveChangesAsync(ct);

        return new IssuedTokenPair(accessToken, _accessMinutes * 60, rawRefresh);
    }

    public ClaimsPrincipal? ValidateAccessToken(string token)
    {
        var handler = new JwtSecurityTokenHandler();
        try
        {
            return handler.ValidateToken(token, new TokenValidationParameters
            {
                ValidateIssuer = true,
                ValidIssuer = _issuer,
                ValidateAudience = true,
                ValidAudience = _audience,
                ValidateIssuerSigningKey = true,
                IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(_signingKey)),
                ValidateLifetime = true,
                ClockSkew = TimeSpan.FromSeconds(30)
            }, out _);
        }
        catch
        {
            return null;
        }
    }

    private static string ResolveSigningKey(IConfiguration configuration)
    {
        var configured = configuration["Jwt:SigningKey"];
        if (!string.IsNullOrWhiteSpace(configured) && configured.Length >= 32)
            return configured;

        // Deterministic fallback only if too short; production MUST set Jwt__SigningKey >= 32 chars
        return "CHANGE_ME_DEVELOPMENT_ONLY_KEY_MINIMUM_32_CHARS_LONG_2026!";
    }
}

public sealed record CreatedSetupKeyResult(SetupKey Entity, string RawKey);

public sealed record CliEnrollmentResult(
    Device Device,
    string RawDeviceToken,
    IReadOnlyList<string> AppliedPresets);

public sealed class SetupKeyService
{
    public CreatedSetupKeyResult CreateSetupKey(
        string name,
        bool isReusable,
        int? maxUses,
        DateTime? expiresAtUtc,
        DeviceOverrideMode defaultOverrideMode,
        IEnumerable<string> autoAssignPresets,
        Guid? createdByUserId)
    {
        string rawKey = TokenCrypto.GenerateSecureToken("nm_sk_", 24);
        var cleanPresets = autoAssignPresets
            .Where(k => BuiltInServicePresets.Find(k) is not null)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

        var entity = new SetupKey
        {
            Name = name.Trim(),
            KeyHash = TokenCrypto.Sha256Hex(rawKey),
            KeyPrefix = rawKey[..Math.Min(14, rawKey.Length)] + "…",
            IsReusable = isReusable,
            MaxUses = isReusable ? maxUses : 1,
            UsedCount = 0,
            ExpiresAtUtc = expiresAtUtc,
            IsRevoked = false,
            DefaultOverrideMode = defaultOverrideMode,
            AutoAssignPresetsCsv = string.Join(',', cleanPresets),
            CreatedByUserId = createdByUserId,
            CreatedAtUtc = DateTime.UtcNow
        };

        return new CreatedSetupKeyResult(entity, rawKey);
    }

    public async Task<(CliEnrollmentResult? Result, string? Error)> EnrollAsync(
        AppDbContext db,
        string rawSetupKey,
        string hostname,
        string? displayName,
        string? lanIp,
        string? netBirdIp,
        OsType osType,
        string? osVersion,
        string? agentVersion,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(rawSetupKey))
            return (null, "Setup key is required.");

        var now = DateTime.UtcNow;
        var keyHash = TokenCrypto.Sha256Hex(rawSetupKey.Trim());
        var setupKey = await db.SetupKeys.FirstOrDefaultAsync(k => k.KeyHash == keyHash, ct);
        if (setupKey is null)
            return (null, "Invalid setup key.");

        if (!setupKey.CanEnroll(now))
            return (null, "Setup key is revoked, expired, or has reached its maximum uses.");

        setupKey.UsedCount++;
        setupKey.LastUsedAtUtc = now;

        var deviceName = !string.IsNullOrWhiteSpace(displayName)
            ? displayName.Trim()
            : (!string.IsNullOrWhiteSpace(hostname) ? hostname.Trim() : $"Server-{Guid.NewGuid().ToString()[..6]}");

        var device = new Device
        {
            Name = deviceName,
            Hostname = string.IsNullOrWhiteSpace(hostname) ? null : hostname.Trim(),
            LanIp = string.IsNullOrWhiteSpace(lanIp) ? null : lanIp.Trim(),
            NetBirdIp = string.IsNullOrWhiteSpace(netBirdIp) ? null : netBirdIp.Trim(),
            OsType = osType == OsType.Unknown ? OsType.Linux : osType,
            OsVersion = string.IsNullOrWhiteSpace(osVersion) ? null : osVersion.Trim(),
            ClientKind = ClientKind.ServerCli,
            AgentVersion = string.IsNullOrWhiteSpace(agentVersion) ? null : agentVersion.Trim(),
            FirewallActive = false,
            DnsLocked = false,
            SetupKeyId = setupKey.Id,
            OverrideMode = setupKey.DefaultOverrideMode,
            IsManagedAgent = true,
            LastSeenUtc = now,
            CreatedAtUtc = now
        };
        db.Devices.Add(device);

        string rawDeviceToken = TokenCrypto.GenerateSecureToken("nm_dt_", 32);
        db.DeviceTokens.Add(new DeviceToken
        {
            DeviceId = device.Id,
            TokenHash = TokenCrypto.Sha256Hex(rawDeviceToken),
            CreatedAtUtc = now
        });

        var appliedPresets = new List<string>();
        if (!string.IsNullOrWhiteSpace(setupKey.AutoAssignPresetsCsv))
        {
            foreach (var presetKey in setupKey.AutoAssignPresetsCsv.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                var preset = BuiltInServicePresets.Find(presetKey);
                if (preset is null) continue;
                appliedPresets.Add(preset.Key);
                foreach (var domain in preset.Domains)
                {
                    db.DnsRules.Add(new DnsRule
                    {
                        Pattern = PolicyEvaluator.NormalizeDomain(domain),
                        MatchType = DomainMatchType.Wildcard,
                        Action = RuleAction.Allow,
                        Scope = RuleScope.Device,
                        DeviceId = device.Id,
                        PresetKey = preset.Key,
                        CreatedByUserId = setupKey.CreatedByUserId,
                        Note = $"Auto-applied preset: {preset.DisplayName}",
                        IsEnabled = true,
                        CreatedAtUtc = now
                    });
                }
            }
        }

        await db.SaveChangesAsync(ct);
        return (new CliEnrollmentResult(device, rawDeviceToken, appliedPresets), null);
    }

    public async Task<DeviceToken?> ValidateDeviceTokenAsync(AppDbContext db, string rawToken, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(rawToken)) return null;
        var hash = TokenCrypto.Sha256Hex(rawToken.Trim());
        var token = await db.DeviceTokens
            .Include(t => t.Device)
            .FirstOrDefaultAsync(t => t.TokenHash == hash && !t.IsRevoked, ct);

        if (token is not null)
        {
            token.LastUsedAtUtc = DateTime.UtcNow;
            await db.SaveChangesAsync(ct);
        }
        return token;
    }
}
