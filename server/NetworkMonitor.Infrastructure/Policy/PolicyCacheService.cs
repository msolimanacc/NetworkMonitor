using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using NetworkMonitor.Core.Domain;
using NetworkMonitor.Core.Policy;
using NetworkMonitor.Infrastructure.Data;

namespace NetworkMonitor.Infrastructure.Policy;

public interface IPolicyCache
{
    PolicySnapshot GetSnapshot();
    Task ReloadAsync(CancellationToken cancellationToken = default);
}

public sealed class PolicyCacheService(
    IServiceScopeFactory scopeFactory,
    IConfiguration configuration,
    ILogger<PolicyCacheService> logger) : BackgroundService, IPolicyCache
{
    private volatile PolicySnapshot _snapshot = PolicySnapshot.Empty;
    private readonly SemaphoreSlim _reloadLock = new(1, 1);

    public PolicySnapshot GetSnapshot() => _snapshot;

    public void SetSnapshotForTests(PolicySnapshot snapshot) => _snapshot = snapshot;

    public async Task ReloadAsync(CancellationToken cancellationToken = default)
    {
        await _reloadLock.WaitAsync(cancellationToken);
        try
        {
            using var scope = scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var now = DateTime.UtcNow;

            var settings = await db.SystemSettings
                .AsNoTracking()
                .ToDictionaryAsync(s => s.Key, s => s.Value, StringComparer.OrdinalIgnoreCase, cancellationToken);

            var masterMode = settings.TryGetValue(SettingKeys.MasterMode, out var mm) && Enum.TryParse<MasterMode>(mm, true, out var parsedMm)
                ? parsedMm
                : MasterMode.Strict;

            var blockedMode = settings.TryGetValue(SettingKeys.BlockedResponseMode, out var bm) && Enum.TryParse<BlockedResponseMode>(bm, true, out var parsedBm)
                ? parsedBm
                : BlockedResponseMode.ZeroIp;

            uint blockedTtl = settings.TryGetValue(SettingKeys.BlockedTtlSeconds, out var ttlStr) && uint.TryParse(ttlStr, out var parsedTtl)
                ? Math.Clamp(parsedTtl, 1, 300)
                : 5;

            var dohServers = SplitCsv(settings.GetValueOrDefault(SettingKeys.UpstreamDoHServers));
            if (dohServers.Count == 0)
                dohServers = ["https://1.1.1.1/dns-query", "https://9.9.9.9/dns-query"];

            var udpServers = SplitCsv(settings.GetValueOrDefault(SettingKeys.UpstreamUdpServers));
            if (udpServers.Count == 0)
                udpServers = ["1.1.1.1:53", "9.9.9.9:53"];

            var protectedDomains = SplitCsv(settings.GetValueOrDefault(SettingKeys.ProtectedDomains))
                .Select(PolicyEvaluator.NormalizeDomain)
                .Where(d => d.Length > 0)
                .ToList();

            var publicUrl = configuration["Server:PublicUrl"];
            if (!string.IsNullOrWhiteSpace(publicUrl)
                && Uri.TryCreate(publicUrl.Trim(), UriKind.Absolute, out var publicUri)
                && !string.IsNullOrWhiteSpace(publicUri.Host)
                && !IPAddress.TryParse(publicUri.Host, out _)
                && !string.Equals(publicUri.Host, "localhost", StringComparison.OrdinalIgnoreCase))
            {
                var normalizedPublicHost = PolicyEvaluator.NormalizeDomain(publicUri.Host);
                if (normalizedPublicHost.Length > 0
                    && !protectedDomains.Contains(normalizedPublicHost, StringComparer.OrdinalIgnoreCase))
                {
                    protectedDomains.Add(normalizedPublicHost);
                }
            }

            var rules = await db.DnsRules
                .AsNoTracking()
                .Where(r => r.IsEnabled && (!r.ExpiresAtUtc.HasValue || r.ExpiresAtUtc.Value > now))
                .Select(r => new PolicyRuleEntry(
                    r.Id,
                    r.Pattern,
                    r.MatchType,
                    r.Action,
                    r.Scope,
                    r.DeviceId,
                    r.UserId,
                    r.ExpiresAtUtc,
                    r.IsEnabled))
                .ToListAsync(cancellationToken);

            var globalHardBlocks = rules.Where(r => r.Scope == RuleScope.GlobalHardBlock).ToArray();
            var globalHardAllows = rules.Where(r => r.Scope == RuleScope.GlobalHardAllow).ToArray();

            var deviceRules = rules
                .Where(r => r.Scope == RuleScope.Device && r.DeviceId.HasValue)
                .GroupBy(r => r.DeviceId!.Value)
                .ToDictionary(g => g.Key, g => (IReadOnlyList<PolicyRuleEntry>)g.ToArray());

            var userRules = rules
                .Where(r => r.Scope == RuleScope.User && r.UserId.HasValue)
                .GroupBy(r => r.UserId!.Value)
                .ToDictionary(g => g.Key, g => (IReadOnlyList<PolicyRuleEntry>)g.ToArray());

            var devices = await db.Devices
                .AsNoTracking()
                .OrderBy(d => d.CreatedAtUtc)
                .Select(d => new
                {
                    d.Id,
                    d.LanIp,
                    d.NetBirdIp,
                    d.OwnerUserId,
                    d.OverrideMode,
                    d.MaintenanceBypassUntilUtc,
                    d.IsManagedAgent,
                    d.ClientKind
                })
                .ToListAsync(cancellationToken);

            var devicesByIp = new Dictionary<string, PolicyDeviceEntry>(StringComparer.OrdinalIgnoreCase);
            foreach (var d in devices.OrderBy(x => x.IsManagedAgent || x.OwnerUserId.HasValue || x.ClientKind == ClientKind.ServerCli ? 1 : 0))
            {
                var entry = new PolicyDeviceEntry(
                    d.Id,
                    d.LanIp,
                    d.NetBirdIp,
                    d.OwnerUserId,
                    d.OverrideMode,
                    d.MaintenanceBypassUntilUtc);

                if (!string.IsNullOrWhiteSpace(d.NetBirdIp))
                {
                    var key = d.NetBirdIp.Trim();
                    if (devicesByIp.TryGetValue(key, out var existing) && existing.Id != entry.Id)
                        logger.LogWarning("Duplicate NetBird IP '{Ip}' mapped to devices {ExistingId} and {NewId}.", key, existing.Id, entry.Id);
                    devicesByIp[key] = entry;
                }
                if (!string.IsNullOrWhiteSpace(d.LanIp))
                {
                    var key = d.LanIp.Trim();
                    if (devicesByIp.TryGetValue(key, out var existing) && existing.Id != entry.Id)
                        logger.LogWarning("Duplicate LAN IP '{Ip}' mapped to devices {ExistingId} and {NewId}.", key, existing.Id, entry.Id);
                    devicesByIp[key] = entry;
                }
            }

            _snapshot = new PolicySnapshot(
                masterMode,
                blockedMode,
                blockedTtl,
                dohServers,
                udpServers,
                protectedDomains,
                globalHardBlocks,
                globalHardAllows,
                deviceRules,
                userRules,
                devicesByIp);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Normal shutdown
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to reload policy snapshot from database.");
        }
        finally
        {
            _reloadLock.Release();
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(30));
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                await ReloadAsync(stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Normal shutdown
        }
    }

    private static List<string> SplitCsv(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return [];
        return value.Split([',', ';', '\n', '\r'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
    }
}
