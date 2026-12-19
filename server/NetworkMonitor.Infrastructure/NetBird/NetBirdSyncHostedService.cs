using System.Net.Http.Headers;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using NetworkMonitor.Core.Domain;
using NetworkMonitor.Core.Policy;
using NetworkMonitor.Infrastructure.Auth;
using NetworkMonitor.Infrastructure.Data;
using NetworkMonitor.Infrastructure.Policy;

namespace NetworkMonitor.Infrastructure.NetBird;

public sealed record NetBirdSyncResult(bool Success, int SyncedCount, string Message);

public sealed class NetBirdSyncHostedService(
    IServiceScopeFactory scopeFactory,
    IHttpClientFactory httpClientFactory,
    IPolicyCache policyCache,
    ISecretProtector secretProtector,
    ILogger<NetBirdSyncHostedService> logger) : BackgroundService
{
    public async Task<NetBirdSyncResult> SyncNowAsync(CancellationToken ct = default)
    {
        try
        {
            using var scope = scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

            var settings = await db.SystemSettings
                .AsNoTracking()
                .Where(s => s.Key == SettingKeys.NetBirdApiUrl || s.Key == SettingKeys.NetBirdApiToken)
                .ToDictionaryAsync(s => s.Key, s => s.Value, ct);

            var apiUrl = settings.GetValueOrDefault(SettingKeys.NetBirdApiUrl)?.Trim().TrimEnd('/');
            var storedToken = settings.GetValueOrDefault(SettingKeys.NetBirdApiToken)?.Trim();
            var apiToken = string.IsNullOrWhiteSpace(storedToken) ? null : secretProtector.Unprotect(storedToken).Trim();

            if (string.IsNullOrWhiteSpace(apiUrl) || string.IsNullOrWhiteSpace(apiToken))
                return new NetBirdSyncResult(false, 0, "NetBird Management API URL or Token is not configured.");

            if (!Uri.TryCreate(apiUrl, UriKind.Absolute, out var baseUri) || baseUri.Scheme != Uri.UriSchemeHttps)
                return new NetBirdSyncResult(false, 0, "NetBird Management API URL must use https://.");

            var client = httpClientFactory.CreateClient("NetBird");
            using var req = new HttpRequestMessage(HttpMethod.Get, $"{apiUrl}/api/peers");
            req.Headers.Authorization = new AuthenticationHeaderValue("Token", apiToken);

            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(10));

            using var res = await client.SendAsync(req, cts.Token);
            if (!res.IsSuccessStatusCode)
                return new NetBirdSyncResult(false, 0, $"NetBird API returned HTTP {(int)res.StatusCode}.");

            await using var stream = await res.Content.ReadAsStreamAsync(cts.Token);
            using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: cts.Token);

            if (doc.RootElement.ValueKind != JsonValueKind.Array)
                return new NetBirdSyncResult(false, 0, "Unexpected NetBird API response format.");

            int count = 0;
            foreach (var peer in doc.RootElement.EnumerateArray())
            {
                string? peerId = peer.TryGetProperty("id", out var idProp) ? idProp.GetString() : null;
                string? ip = peer.TryGetProperty("ip", out var ipProp) ? ipProp.GetString() : null;
                string? name = peer.TryGetProperty("name", out var nameProp) ? nameProp.GetString() : null;
                string? hostname = peer.TryGetProperty("hostname", out var hostProp) ? hostProp.GetString() : null;
                string? os = peer.TryGetProperty("os", out var osProp) ? osProp.GetString() : null;
                DateTime lastSeen = peer.TryGetProperty("last_seen", out var seenProp) && seenProp.TryGetDateTime(out var dt)
                    ? dt.ToUniversalTime()
                    : DateTime.UtcNow;

                if (string.IsNullOrWhiteSpace(peerId)) continue;
                if (!IpValidation.TryNormalizeClientIp(ip, out var normalizedIp, out _))
                    normalizedIp = null;

                var existing = await db.Devices.FirstOrDefaultAsync(d => d.NetBirdPeerId == peerId, ct);
                if (existing is null)
                {
                    if (normalizedIp is not null && await db.Devices.AnyAsync(d => d.NetBirdIp == normalizedIp, ct))
                        normalizedIp = null;

                    existing = new Device
                    {
                        NetBirdPeerId = peerId,
                        Name = Truncate(!string.IsNullOrWhiteSpace(name) ? name : (hostname ?? peerId), 128)!,
                        Hostname = Truncate(hostname, 255),
                        NetBirdIp = normalizedIp,
                        OsType = MapOsType(os),
                        OsVersion = Truncate(os, 128),
                        ClientKind = ClientKind.LanOnly,
                        OverrideMode = DeviceOverrideMode.Inherit,
                        LastSeenUtc = lastSeen,
                        CreatedAtUtc = DateTime.UtcNow
                    };
                    db.Devices.Add(existing);
                }
                else
                {
                    if (normalizedIp is not null && normalizedIp != existing.NetBirdIp
                        && !await db.Devices.AnyAsync(d => d.Id != existing.Id && d.NetBirdIp == normalizedIp, ct))
                    {
                        existing.NetBirdIp = normalizedIp;
                    }
                    existing.Hostname = Truncate(hostname, 255) ?? existing.Hostname;
                    existing.OsType = existing.OsType == OsType.Unknown ? MapOsType(os) : existing.OsType;
                    existing.OsVersion ??= Truncate(os, 128);
                    if (lastSeen > existing.LastSeenUtc)
                        existing.LastSeenUtc = lastSeen;
                }
                count++;
            }

            await db.SaveChangesAsync(ct);
            await policyCache.ReloadAsync(ct);
            return new NetBirdSyncResult(true, count, $"Synced {count} NetBird peer(s).");
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return new NetBirdSyncResult(false, 0, "Sync canceled.");
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "NetBird Management API sync failed.");
            return new NetBirdSyncResult(false, 0, ex.Message);
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(60));
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                await SyncNowAsync(stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Normal shutdown
        }
    }

    private static string? Truncate(string? value, int maxLen)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var trimmed = value.Trim();
        return trimmed.Length > maxLen ? trimmed[..maxLen] : trimmed;
    }

    private static OsType MapOsType(string? os)
    {
        if (string.IsNullOrWhiteSpace(os)) return OsType.Unknown;
        var lower = os.ToLowerInvariant();
        if (lower.Contains("win")) return OsType.Windows;
        if (lower.Contains("darwin") || lower.Contains("mac")) return OsType.MacOS;
        if (lower.Contains("android")) return OsType.Android;
        if (lower.Contains("ios") || lower.Contains("ipad")) return OsType.iOS;
        if (lower.Contains("linux") || lower.Contains("ubuntu") || lower.Contains("debian")) return OsType.Linux;
        return OsType.Unknown;
    }
}
