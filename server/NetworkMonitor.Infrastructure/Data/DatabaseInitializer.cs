using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using NetworkMonitor.Core.Domain;
using NetworkMonitor.Infrastructure.Auth;

namespace NetworkMonitor.Infrastructure.Data;

public static class DatabaseInitializer
{
    public static async Task InitializeAsync(IServiceProvider services, CancellationToken cancellationToken = default)
    {
        using var scope = services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var config = scope.ServiceProvider.GetRequiredService<IConfiguration>();
        var passwordService = scope.ServiceProvider.GetRequiredService<IPasswordService>();
        var secretProtector = scope.ServiceProvider.GetService<ISecretProtector>();
        var logger = scope.ServiceProvider.GetRequiredService<ILoggerFactory>().CreateLogger("DatabaseInitializer");

        if (db.Database.IsRelational())
        {
            if (db.Database.GetMigrations().Any())
            {
                var pending = (await db.Database.GetPendingMigrationsAsync(cancellationToken)).ToList();
                if (pending.Count > 0)
                    logger.LogInformation("Applying {Count} pending EF Core migrations...", pending.Count);
                await db.Database.MigrateAsync(cancellationToken);
            }
            else
            {
                await db.Database.EnsureCreatedAsync(cancellationToken);
            }
        }
        else
        {
            await db.Database.EnsureCreatedAsync(cancellationToken);
        }

        // Seed default settings
        var defaults = new Dictionary<string, string>
        {
            [SettingKeys.MasterMode] = MasterMode.Strict.ToString(),
            [SettingKeys.BlockedResponseMode] = BlockedResponseMode.ZeroIp.ToString(),
            [SettingKeys.BlockedTtlSeconds] = "5",
            [SettingKeys.UpstreamDoHServers] = config["Dns:UpstreamDoHServers"] ?? "https://1.1.1.1/dns-query,https://9.9.9.9/dns-query",
            [SettingKeys.UpstreamUdpServers] = config["Dns:UpstreamUdpServers"] ?? "1.1.1.1:53,9.9.9.9:53",
            [SettingKeys.LogRetentionDays] = config["Dns:LogRetentionDays"] ?? "30",
            [SettingKeys.ProtectedDomains] = config["Dns:ProtectedDomains"] ?? string.Empty,
            [SettingKeys.NetBirdApiUrl] = config["NetBird:ApiUrl"] ?? string.Empty,
            [SettingKeys.NetBirdApiToken] = string.IsNullOrEmpty(config["NetBird:ApiToken"])
                ? string.Empty
                : (secretProtector?.Protect(config["NetBird:ApiToken"]!) ?? config["NetBird:ApiToken"]!)
        };

        var existingKeys = await db.SystemSettings.Select(s => s.Key).ToHashSetAsync(cancellationToken);
        foreach (var (key, value) in defaults)
        {
            if (!existingKeys.Contains(key))
            {
                db.SystemSettings.Add(new SystemSetting
                {
                    Key = key,
                    Value = value,
                    UpdatedAtUtc = DateTime.UtcNow
                });
            }
        }

        // Seed initial Admin user if no Admin exists
        if (!await db.Users.AnyAsync(u => u.Role == UserRole.Admin, cancellationToken))
        {
            var env = scope.ServiceProvider.GetService<IHostEnvironment>();
            bool isDevelopment = env?.IsDevelopment() == true;

            var adminUsername = config["Admin:Username"]?.Trim();
            if (string.IsNullOrWhiteSpace(adminUsername))
                adminUsername = "admin";

            var adminPassword = config["Admin:Password"];
            if (!isDevelopment && (string.IsNullOrWhiteSpace(adminPassword)
                || adminPassword.Length < 10
                || adminPassword is "ChangeMe!12345" or "replace-with-strong-admin-password"))
            {
                throw new InvalidOperationException(
                    "Admin__Password must be set to a strong password (minimum 10 characters, not a placeholder) before starting in production.");
            }

            if (string.IsNullOrWhiteSpace(adminPassword))
                adminPassword = "ChangeMe!12345";

            var admin = new AppUser
            {
                Username = adminUsername,
                Role = UserRole.Admin,
                CanSelfApprove = true,
                IsActive = true,
                CreatedAtUtc = DateTime.UtcNow
            };
            admin.PasswordHash = passwordService.HashPassword(admin, adminPassword);
            db.Users.Add(admin);

            logger.LogWarning("Seeded initial Admin account '{Username}'. Change password immediately after first login.", adminUsername);
        }

        await db.SaveChangesAsync(cancellationToken);
    }
}
