using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using NetworkMonitor.Core.Dns;
using NetworkMonitor.Core.Domain;
using NetworkMonitor.Core.Policy;
using NetworkMonitor.Core.Realtime;
using NetworkMonitor.Infrastructure.Data;
using NetworkMonitor.Infrastructure.Logging;
using NetworkMonitor.Infrastructure.Policy;

namespace NetworkMonitor.Infrastructure.Dns;

public sealed class DnsGatekeeperHostedService(
    IPolicyCache policyCache,
    IUpstreamDnsResolver upstreamResolver,
    IBatchedQueryLogWriter logWriter,
    IRealtimeEventBus eventBus,
    IServiceScopeFactory scopeFactory,
    IConfiguration configuration,
    ILogger<DnsGatekeeperHostedService> logger) : BackgroundService
{
    private const int MaxUnknownIpCacheEntries = 4096;
    private const int MaxTcpQueryBytes = 4096;
    private const int MaxRateLimitBuckets = 4096;
    private const int MaxActiveTcpPerIp = 8;

    private readonly bool _enabled = configuration.GetValue("Dns:Enabled", true);
    private readonly string _bindAddress = configuration["Dns:BindAddress"] ?? "0.0.0.0";
    private readonly int _configuredPort = configuration.GetValue("Dns:Port", 53);
    private readonly bool _autoDiscoverPublicIps = configuration.GetValue("Dns:AutoDiscoverPublicIps", false);
    private readonly int _maxQueriesPerSecondPerIp = configuration.GetValue("Dns:MaxQueriesPerSecondPerIp", 150);

    private readonly ConcurrentDictionary<string, DateTime> _seenUnknownIps = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, RateBucket> _rateBuckets = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, int> _activeTcpPerIp = new(StringComparer.OrdinalIgnoreCase);
    private readonly SemaphoreSlim _udpConcurrency = new(256, 256);
    private readonly SemaphoreSlim _tcpConcurrency = new(64, 64);
    private long _lastBucketEvictSecond = -1;
    private int _reloadPending;

    public int BoundUdpPort { get; private set; }
    public int BoundTcpPort { get; private set; }
    public bool IsEnabled => _enabled;

    private readonly TaskCompletionSource _ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public Task WaitUntilReadyAsync(CancellationToken ct = default) => _ready.Task.WaitAsync(ct);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!_enabled)
        {
            logger.LogInformation("DNS Gatekeeper listener disabled by configuration (Dns:Enabled=false).");
            _ready.TrySetResult();
            return;
        }

        var bindIp = IPAddress.TryParse(_bindAddress, out var ip) ? ip : IPAddress.Any;
        using var udpClient = new UdpClient(new IPEndPoint(bindIp, _configuredPort));
        BoundUdpPort = ((IPEndPoint)udpClient.Client.LocalEndPoint!).Port;

        var tcpListener = new TcpListener(bindIp, _configuredPort == 0 ? BoundUdpPort : _configuredPort);
        tcpListener.Start();
        BoundTcpPort = ((IPEndPoint)tcpListener.LocalEndpoint).Port;

        logger.LogInformation("DNS Gatekeeper listening on {BindIp} (UDP:{UdpPort}, TCP:{TcpPort})", bindIp, BoundUdpPort, BoundTcpPort);
        _ready.TrySetResult();

        var udpTask = RunUdpLoopAsync(udpClient, stoppingToken);
        var tcpTask = RunTcpLoopAsync(tcpListener, stoppingToken);
        var maintenanceTask = RunMaintenanceLoopAsync(stoppingToken);

        try
        {
            await Task.WhenAll(udpTask, tcpTask, maintenanceTask);
        }
        catch (OperationCanceledException)
        {
            // Normal shutdown
        }
        finally
        {
            tcpListener.Stop();
        }
    }

    private async Task RunMaintenanceLoopAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(5));
        try
        {
            while (await timer.WaitForNextTickAsync(ct))
            {
                if (Interlocked.Exchange(ref _reloadPending, 0) == 1)
                {
                    await policyCache.ReloadAsync(ct);
                }

                PruneStaleEntries(_seenUnknownIps, TimeSpan.FromMinutes(10), MaxUnknownIpCacheEntries);
                PruneStaleBuckets();
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // Normal shutdown
        }
    }

    private async Task RunUdpLoopAsync(UdpClient udpClient, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            UdpReceiveResult received;
            try
            {
                received = await udpClient.ReceiveAsync(ct);
            }
            catch (OperationCanceledException) { break; }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "UDP DNS receive error.");
                continue;
            }

            var clientIp = NormalizeClientIp(received.RemoteEndPoint.Address);
            if (!AllowRateLimit(clientIp))
                continue;

            if (!_udpConcurrency.Wait(0))
            {
                logger.LogDebug("Dropping UDP DNS query due to concurrency limit.");
                continue;
            }

            _ = Task.Run(async () =>
            {
                try
                {
                    var response = await ProcessPacketAsync(received.Buffer, clientIp, ct);
                    if (response is not null)
                        await udpClient.SendAsync(response, received.RemoteEndPoint, ct);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    logger.LogDebug(ex, "UDP DNS query handling error.");
                }
                finally
                {
                    _udpConcurrency.Release();
                }
            }, ct);
        }
    }

    private async Task RunTcpLoopAsync(TcpListener listener, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await listener.AcceptTcpClientAsync(ct);
            }
            catch (OperationCanceledException) { break; }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "TCP DNS accept error.");
                continue;
            }

            var remoteIp = client.Client.RemoteEndPoint is IPEndPoint ep
                ? NormalizeClientIp(ep.Address)
                : "unknown";
            if (!AllowRateLimit(remoteIp) || !TryAcquireTcpIpSlot(remoteIp))
            {
                client.Dispose();
                continue;
            }

            if (!_tcpConcurrency.Wait(0))
            {
                ReleaseTcpIpSlot(remoteIp);
                client.Dispose();
                continue;
            }

            _ = Task.Run(async () =>
            {
                using (client)
                {
                    try
                    {
                        var stream = client.GetStream();
                        var lenBuf = new byte[2];
                        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                        timeoutCts.CancelAfter(TimeSpan.FromSeconds(5));

                        await stream.ReadExactlyAsync(lenBuf, timeoutCts.Token);
                        int msgLen = BinaryPrimitives.ReadUInt16BigEndian(lenBuf);
                        if (msgLen is <= 0 or > MaxTcpQueryBytes) return;

                        var queryBuf = new byte[msgLen];
                        await stream.ReadExactlyAsync(queryBuf, timeoutCts.Token);

                        var response = await ProcessPacketAsync(queryBuf, remoteIp, timeoutCts.Token);
                        if (response is null) return;

                        var outBuf = new byte[2 + response.Length];
                        BinaryPrimitives.WriteUInt16BigEndian(outBuf.AsSpan(0, 2), (ushort)response.Length);
                        response.CopyTo(outBuf.AsSpan(2));
                        await stream.WriteAsync(outBuf, timeoutCts.Token);
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        logger.LogDebug(ex, "TCP DNS client handling error.");
                    }
                    finally
                    {
                        _tcpConcurrency.Release();
                        ReleaseTcpIpSlot(remoteIp);
                    }
                }
            }, ct);
        }
    }

    internal async Task<byte[]?> ProcessPacketAsync(byte[] rawQuery, string clientIp, CancellationToken ct)
    {
        if (!DnsPacketCodec.TryParseQuery(rawQuery, out var parsedQuery))
            return null;

        var sw = Stopwatch.StartNew();
        var snapshot = policyCache.GetSnapshot();
        var now = DateTime.UtcNow;

        var decision = PolicyEvaluator.Evaluate(snapshot, clientIp, parsedQuery.NormalizedDomain, now);

        // Auto-discover unknown non-loopback LAN / NetBird clients asynchronously
        if (decision.DeviceId is null
            && !PolicyEvaluator.IsLoopbackIp(clientIp)
            && IPAddress.TryParse(clientIp, out var ipAddr)
            && (_autoDiscoverPublicIps || IpValidation.IsPrivateOrMeshIp(ipAddr)))
        {
            ScheduleDeviceAutoDiscovery(clientIp);
        }

        byte[] response;
        if (decision.Action == RuleAction.Deny)
        {
            response = DnsPacketCodec.BuildBlockedResponse(
                rawQuery,
                parsedQuery,
                snapshot.BlockedResponseMode,
                snapshot.BlockedTtlSeconds);
        }
        else
        {
            response = await upstreamResolver.ResolveAsync(rawQuery, parsedQuery, snapshot, ct)
                ?? DnsPacketCodec.BuildServFailResponse(rawQuery);
        }

        sw.Stop();

        var log = new DnsQueryLog
        {
            TimestampUtc = now,
            ClientIp = clientIp,
            DeviceId = decision.DeviceId,
            Domain = parsedQuery.NormalizedDomain,
            QueryType = parsedQuery.QTypeName,
            ActionTaken = decision.Action,
            Reason = decision.Reason,
            MatchedRuleId = decision.MatchedRuleId,
            LatencyMs = Math.Round(sw.Elapsed.TotalMilliseconds, 2)
        };

        logWriter.Enqueue(log);

        _ = eventBus.PublishAsync(new RealtimeEvent(
            "dns.query",
            now,
            decision.DeviceId,
            decision.OwnerUserId,
            new
            {
                clientIp,
                domain = parsedQuery.NormalizedDomain,
                queryType = parsedQuery.QTypeName,
                actionTaken = decision.Action.ToString(),
                reason = decision.Reason,
                latencyMs = log.LatencyMs
            }), ct);

        return response;
    }

    private bool AllowRateLimit(string clientIp)
    {
        if (_maxQueriesPerSecondPerIp <= 0 || PolicyEvaluator.IsLoopbackIp(clientIp))
            return true;

        long nowSec = Environment.TickCount64 / 1000;
        if (!_rateBuckets.ContainsKey(clientIp) && _rateBuckets.Count >= MaxRateLimitBuckets)
        {
            // Evict expired/oldest buckets instead of globally blocking legitimate new clients
            EvictRateBuckets(nowSec);
        }

        var bucket = _rateBuckets.GetOrAdd(clientIp, _ => new RateBucket(nowSec));
        lock (bucket)
        {
            if (Volatile.Read(ref bucket.WindowSecond) != nowSec)
            {
                Volatile.Write(ref bucket.WindowSecond, nowSec);
                bucket.Count = 0;
            }
            bucket.Count++;
            return bucket.Count <= _maxQueriesPerSecondPerIp;
        }
    }

    private bool TryAcquireTcpIpSlot(string clientIp)
    {
        if (PolicyEvaluator.IsLoopbackIp(clientIp))
            return true;

        int updated = _activeTcpPerIp.AddOrUpdate(clientIp, 1, (_, current) => current + 1);
        if (updated > MaxActiveTcpPerIp)
        {
            ReleaseTcpIpSlot(clientIp);
            return false;
        }
        return true;
    }

    private void ReleaseTcpIpSlot(string clientIp)
    {
        if (PolicyEvaluator.IsLoopbackIp(clientIp))
            return;

        while (_activeTcpPerIp.TryGetValue(clientIp, out int current))
        {
            if (current <= 1)
            {
                if (_activeTcpPerIp.TryRemove(new KeyValuePair<string, int>(clientIp, current)))
                    return;
            }
            else if (_activeTcpPerIp.TryUpdate(clientIp, current - 1, current))
            {
                return;
            }
        }
    }

    private void EvictRateBuckets(long nowSec)
    {
        // Throttle full-dictionary eviction to at most once per second on the hot receive path
        long last = Volatile.Read(ref _lastBucketEvictSecond);
        if (nowSec == last || Interlocked.CompareExchange(ref _lastBucketEvictSecond, nowSec, last) != last)
            return;

        foreach (var kvp in _rateBuckets)
        {
            if (nowSec - Volatile.Read(ref kvp.Value.WindowSecond) > 5)
                _rateBuckets.TryRemove(kvp.Key, out _);
        }

        if (_rateBuckets.Count >= MaxRateLimitBuckets)
        {
            int toDrop = Math.Max(1, _rateBuckets.Count - MaxRateLimitBuckets + 64);
            foreach (var key in _rateBuckets.OrderBy(k => Volatile.Read(ref k.Value.WindowSecond)).Take(toDrop).Select(k => k.Key).ToList())
                _rateBuckets.TryRemove(key, out _);
        }
    }

    private void ScheduleDeviceAutoDiscovery(string clientIp)
    {
        var now = DateTime.UtcNow;
        if (_seenUnknownIps.Count >= MaxUnknownIpCacheEntries && !_seenUnknownIps.ContainsKey(clientIp))
            return;

        if (_seenUnknownIps.TryGetValue(clientIp, out var lastAttempt) && (now - lastAttempt) < TimeSpan.FromMinutes(2))
            return;

        // Atomic update check to reduce duplicate discovery tasks on concurrent bursts
        if (!_seenUnknownIps.TryAdd(clientIp, now))
        {
            if (!_seenUnknownIps.TryUpdate(clientIp, now, lastAttempt))
                return;
        }

        _ = Task.Run(async () =>
        {
            try
            {
                using var scope = scopeFactory.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                bool exists = await db.Devices.AnyAsync(d => d.LanIp == clientIp || d.NetBirdIp == clientIp);
                if (!exists)
                {
                    bool isNetBird = IPAddress.TryParse(clientIp, out var parsedIp) && IpValidation.IsNetBirdCgnatIp(parsedIp);
                    db.Devices.Add(new Device
                    {
                        Name = $"Unassigned ({clientIp})",
                        LanIp = isNetBird ? null : clientIp,
                        NetBirdIp = isNetBird ? clientIp : null,
                        ClientKind = ClientKind.LanOnly,
                        OverrideMode = DeviceOverrideMode.Inherit,
                        LastSeenUtc = DateTime.UtcNow,
                        CreatedAtUtc = DateTime.UtcNow
                    });
                    await db.SaveChangesAsync();
                    Interlocked.Exchange(ref _reloadPending, 1);
                }
            }
            catch (Exception ex)
            {
                logger.LogDebug(ex, "Auto-discovery failed for {ClientIp}", clientIp);
            }
        });
    }

    private static void PruneStaleEntries(ConcurrentDictionary<string, DateTime> dict, TimeSpan maxAge, int maxEntries)
    {
        var cutoff = DateTime.UtcNow - maxAge;
        foreach (var kvp in dict)
        {
            if (kvp.Value < cutoff)
                dict.TryRemove(kvp.Key, out _);
        }

        if (dict.Count > maxEntries)
        {
            foreach (var key in dict.OrderBy(k => k.Value).Take(dict.Count - maxEntries).Select(k => k.Key).ToList())
                dict.TryRemove(key, out _);
        }
    }

    private void PruneStaleBuckets()
    {
        long nowSec = Environment.TickCount64 / 1000;
        foreach (var kvp in _rateBuckets)
        {
            if (nowSec - Volatile.Read(ref kvp.Value.WindowSecond) > 30)
                _rateBuckets.TryRemove(kvp.Key, out _);
        }
    }

    private static string NormalizeClientIp(IPAddress address) =>
        address.IsIPv4MappedToIPv6 ? address.MapToIPv4().ToString() : address.ToString();

    private sealed class RateBucket(long windowSecond)
    {
        public long WindowSecond = windowSecond;
        public int Count;
    }
}
