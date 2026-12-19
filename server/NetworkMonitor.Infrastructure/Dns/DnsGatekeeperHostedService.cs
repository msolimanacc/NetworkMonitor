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
    private readonly bool _enabled = configuration.GetValue("Dns:Enabled", true);
    private readonly string _bindAddress = configuration["Dns:BindAddress"] ?? "0.0.0.0";
    private readonly int _configuredPort = configuration.GetValue("Dns:Port", 53);
    private readonly ConcurrentDictionary<string, DateTime> _seenUnknownIps = new(StringComparer.OrdinalIgnoreCase);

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

        try
        {
            await Task.WhenAll(udpTask, tcpTask);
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

            _ = Task.Run(async () =>
            {
                try
                {
                    var response = await ProcessPacketAsync(received.Buffer, NormalizeClientIp(received.RemoteEndPoint.Address), ct);
                    if (response is not null)
                        await udpClient.SendAsync(response, received.RemoteEndPoint, ct);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    logger.LogDebug(ex, "UDP DNS query handling error.");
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
                        if (msgLen is <= 0 or > 65535) return;

                        var queryBuf = new byte[msgLen];
                        await stream.ReadExactlyAsync(queryBuf, timeoutCts.Token);

                        var remoteIp = NormalizeClientIp(((IPEndPoint)client.Client.RemoteEndPoint!).Address);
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
                }
            }, ct);
        }
    }

    private async Task<byte[]?> ProcessPacketAsync(byte[] rawQuery, string clientIp, CancellationToken ct)
    {
        if (!DnsPacketCodec.TryParseQuery(rawQuery, out var parsedQuery))
            return null;

        var sw = Stopwatch.StartNew();
        var snapshot = policyCache.GetSnapshot();
        var now = DateTime.UtcNow;

        var decision = PolicyEvaluator.Evaluate(snapshot, clientIp, parsedQuery.NormalizedDomain, now);

        // Auto-discover unknown non-loopback LAN / NetBird clients asynchronously
        if (decision.DeviceId is null && !PolicyEvaluator.IsLoopbackIp(clientIp))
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

    private void ScheduleDeviceAutoDiscovery(string clientIp)
    {
        var now = DateTime.UtcNow;
        if (_seenUnknownIps.TryGetValue(clientIp, out var lastAttempt) && (now - lastAttempt) < TimeSpan.FromMinutes(2))
            return;

        _seenUnknownIps[clientIp] = now;
        _ = Task.Run(async () =>
        {
            try
            {
                using var scope = scopeFactory.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                bool exists = await db.Devices.AnyAsync(d => d.LanIp == clientIp || d.NetBirdIp == clientIp);
                if (!exists)
                {
                    bool isNetBird = clientIp.StartsWith("100.", StringComparison.Ordinal);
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
                    await policyCache.ReloadAsync();
                }
            }
            catch (Exception ex)
            {
                logger.LogDebug(ex, "Auto-discovery failed for {ClientIp}", clientIp);
            }
        });
    }

    private static string NormalizeClientIp(IPAddress address) =>
        address.IsIPv4MappedToIPv6 ? address.MapToIPv4().ToString() : address.ToString();
}
