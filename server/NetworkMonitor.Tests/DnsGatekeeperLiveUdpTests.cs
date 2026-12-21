using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using NetworkMonitor.Core.Dns;
using NetworkMonitor.Core.Domain;
using NetworkMonitor.Core.Policy;
using NetworkMonitor.Core.Realtime;
using NetworkMonitor.Infrastructure.Data;
using NetworkMonitor.Infrastructure.Dns;
using NetworkMonitor.Infrastructure.Logging;
using NetworkMonitor.Infrastructure.Policy;
using Xunit;

namespace NetworkMonitor.Tests;

public sealed class DnsGatekeeperLiveUdpTests
{
    private sealed class FakeUpstreamResolver : IUpstreamDnsResolver
    {
        public Task<byte[]?> ResolveAsync(byte[] rawQuery, DnsQueryPacket parsedQuery, PolicySnapshot snapshot, CancellationToken cancellationToken = default)
        {
            // Return 93.184.216.34 for allowed queries
            var resp = DnsPacketCodec.BuildBlockedResponse(rawQuery, parsedQuery, BlockedResponseMode.ZeroIp, 60);
            int ipOffset = parsedQuery.QuestionEndOffset + 12;
            resp[ipOffset] = 93;
            resp[ipOffset + 1] = 184;
            resp[ipOffset + 2] = 216;
            resp[ipOffset + 3] = 34;
            return Task.FromResult<byte[]?>(resp);
        }
    }

    private sealed class NoOpLogWriter : IBatchedQueryLogWriter
    {
        public void Enqueue(DnsQueryLog log) { }
    }

    private sealed class FixedPolicyCache(PolicySnapshot initial) : IPolicyCache
    {
        public PolicySnapshot Snapshot { get; set; } = initial;
        public PolicySnapshot GetSnapshot() => Snapshot;
        public Task ReloadAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

    [Fact]
    public async Task LiveUdpDns_BlocksByDefault_ThenAllowsAfterRuleUpdate()
    {
        var services = new ServiceCollection();
        services.AddDbContext<AppDbContext>(o => o.UseInMemoryDatabase(Guid.NewGuid().ToString()));
        using var sp = services.BuildServiceProvider();

        // Bind to non-loopback device entry? Wait: 127.0.0.1 is anti-lockout!
        // Test with MonitorOnly vs Lockdown to verify full live UDP/TCP wire cycle on loopback.
        var cache = new FixedPolicyCache(new PolicySnapshot(
            MasterMode.Strict,
            BlockedResponseMode.ZeroIp,
            5,
            [],
            [],
            [],
            [],
            [],
            new Dictionary<Guid, IReadOnlyList<PolicyRuleEntry>>(),
            new Dictionary<Guid, IReadOnlyList<PolicyRuleEntry>>(),
            new Dictionary<string, PolicyDeviceEntry>()));

        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Dns:Enabled"] = "true",
            ["Dns:BindAddress"] = "127.0.0.1",
            ["Dns:Port"] = "0"
        }).Build();

        var service = new DnsGatekeeperHostedService(
            cache,
            new FakeUpstreamResolver(),
            new NoOpLogWriter(),
            NullRealtimeEventBus.Instance,
            sp.GetRequiredService<IServiceScopeFactory>(),
            config,
            NullLogger<DnsGatekeeperHostedService>.Instance);

        using var cts = new CancellationTokenSource();
        await service.StartAsync(cts.Token);
        await service.WaitUntilReadyAsync(cts.Token);

        int port = service.BoundUdpPort;
        Assert.True(port > 0);

        try
        {
            // UDP query on loopback (anti-lockout allows -> resolves via fake upstream to 93.184.216.34)
            var query = DnsPacketCodecTests.BuildQueryPacket(0x5555, "example.com", 1);
            using var udp = new UdpClient();
            await udp.SendAsync(query, new IPEndPoint(IPAddress.Loopback, port));
            var recv = await udp.ReceiveAsync(cts.Token);
            Assert.Equal(0x5555, BinaryPrimitives.ReadUInt16BigEndian(recv.Buffer.AsSpan(0, 2)));
            Assert.Equal(93, recv.Buffer[^4]);
            Assert.Equal(184, recv.Buffer[^3]);

            // TCP query on same port
            using var tcp = new TcpClient();
            await tcp.ConnectAsync(IPAddress.Loopback, port, cts.Token);
            var stream = tcp.GetStream();
            var lenPrefix = new byte[2];
            BinaryPrimitives.WriteUInt16BigEndian(lenPrefix, (ushort)query.Length);
            await stream.WriteAsync(lenPrefix, cts.Token);
            await stream.WriteAsync(query, cts.Token);

            var respLenBuf = new byte[2];
            await stream.ReadExactlyAsync(respLenBuf, cts.Token);
            int respLen = BinaryPrimitives.ReadUInt16BigEndian(respLenBuf);
            var tcpResp = new byte[respLen];
            await stream.ReadExactlyAsync(tcpResp, cts.Token);
            Assert.Equal(0x5555, BinaryPrimitives.ReadUInt16BigEndian(tcpResp.AsSpan(0, 2)));
            Assert.Equal(93, tcpResp[^4]);

            // Non-loopback unknown LAN client MUST be blocked by default-deny (returns 0.0.0.0)
            var blockedResp = await service.ProcessPacketAsync(query, "192.0.2.200", cts.Token);
            Assert.NotNull(blockedResp);
            Assert.Equal(new byte[] { 0, 0, 0, 0 }, blockedResp![^4..]);

            // Adding a device rule allows that non-loopback client
            var devId = Guid.NewGuid();
            var dev = new PolicyDeviceEntry(devId, "192.0.2.200", null, null, DeviceOverrideMode.Inherit, null);
            cache.Snapshot = cache.Snapshot with
            {
                DevicesByIp = new Dictionary<string, PolicyDeviceEntry> { ["192.0.2.200"] = dev },
                DeviceRules = new Dictionary<Guid, IReadOnlyList<PolicyRuleEntry>>
                {
                    [devId] = [new PolicyRuleEntry(Guid.NewGuid(), "example.com", DomainMatchType.Wildcard, RuleAction.Allow, RuleScope.Device, devId, null, null, true)]
                }
            };
            var allowedResp = await service.ProcessPacketAsync(query, "192.0.2.200", cts.Token);
            Assert.NotNull(allowedResp);
            Assert.Equal(new byte[] { 93, 184, 216, 34 }, allowedResp![^4..]);
        }
        finally
        {
            await service.StopAsync(CancellationToken.None);
        }
    }
}
