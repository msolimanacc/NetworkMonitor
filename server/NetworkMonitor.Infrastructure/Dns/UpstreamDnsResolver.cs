using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;
using NetworkMonitor.Core.Dns;
using NetworkMonitor.Core.Policy;

namespace NetworkMonitor.Infrastructure.Dns;

public interface IUpstreamDnsResolver
{
    Task<byte[]?> ResolveAsync(byte[] rawQuery, DnsQueryPacket parsedQuery, PolicySnapshot snapshot, CancellationToken cancellationToken = default);
}

public sealed class UpstreamDnsResolver(
    IHttpClientFactory httpClientFactory,
    IMemoryCache cache,
    ILogger<UpstreamDnsResolver> logger) : IUpstreamDnsResolver
{
    private static readonly MediaTypeHeaderValue DnsMessageType = new("application/dns-message");

    public async Task<byte[]?> ResolveAsync(
        byte[] rawQuery,
        DnsQueryPacket parsedQuery,
        PolicySnapshot snapshot,
        CancellationToken cancellationToken = default)
    {
        var cacheKey = $"dns:{parsedQuery.NormalizedDomain}:{parsedQuery.QType}";
        if (cache.TryGetValue<byte[]>(cacheKey, out var cached) && cached is not null)
        {
            byte[] copy = (byte[])cached.Clone();
            DnsPacketCodec.RewriteTransactionId(copy, parsedQuery.TransactionId);
            return copy;
        }

        // Primary: DNS-over-HTTPS (by IP endpoints to avoid bootstrap deadlocks)
        byte[]? response = await TryDoHAsync(rawQuery, snapshot.UpstreamDoHServers, cancellationToken);

        // Fallback: plain UDP forwarding
        response ??= await TryUdpFallbackAsync(rawQuery, snapshot.UpstreamUdpServers, cancellationToken);

        if (response is null)
            return null;

        uint ttl = DnsPacketCodec.ExtractMinimumTtlSeconds(response, fallbackSeconds: 30, minSeconds: 5, maxSeconds: 300);
        cache.Set(cacheKey, (byte[])response.Clone(), TimeSpan.FromSeconds(ttl));

        DnsPacketCodec.RewriteTransactionId(response, parsedQuery.TransactionId);
        return response;
    }

    private async Task<byte[]?> TryDoHAsync(byte[] rawQuery, IReadOnlyList<string> endpoints, CancellationToken ct)
    {
        if (endpoints.Count == 0) return null;
        var client = httpClientFactory.CreateClient("DoH");

        foreach (var endpoint in endpoints)
        {
            try
            {
                using var req = new HttpRequestMessage(HttpMethod.Post, endpoint)
                {
                    Content = new ByteArrayContent(rawQuery)
                };
                req.Content.Headers.ContentType = DnsMessageType;
                req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/dns-message"));

                using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                cts.CancelAfter(TimeSpan.FromSeconds(3));

                using var res = await client.SendAsync(req, cts.Token);
                if (res.IsSuccessStatusCode)
                    return await res.Content.ReadAsByteArrayAsync(cts.Token);
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                logger.LogDebug(ex, "DoH upstream {Endpoint} failed, trying next.", endpoint);
            }
        }

        return null;
    }

    private async Task<byte[]?> TryUdpFallbackAsync(byte[] rawQuery, IReadOnlyList<string> servers, CancellationToken ct)
    {
        foreach (var server in servers)
        {
            try
            {
                var endpoint = ParseHostPort(server, 53);
                if (endpoint is null) continue;

                using var udp = new UdpClient(endpoint.AddressFamily);
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                cts.CancelAfter(TimeSpan.FromSeconds(2));

                await udp.SendAsync(rawQuery, endpoint, cts.Token);
                var result = await udp.ReceiveAsync(cts.Token);
                return result.Buffer;
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                logger.LogDebug(ex, "UDP upstream {Server} failed, trying next.", server);
            }
        }

        return null;
    }

    private static IPEndPoint? ParseHostPort(string raw, int defaultPort)
    {
        var trimmed = raw.Trim();
        int port = defaultPort;
        string host = trimmed;

        if (trimmed.Contains(':') && !trimmed.StartsWith('['))
        {
            var lastColon = trimmed.LastIndexOf(':');
            if (int.TryParse(trimmed[(lastColon + 1)..], out var parsedPort))
            {
                host = trimmed[..lastColon];
                port = parsedPort;
            }
        }

        return IPAddress.TryParse(host, out var ip) ? new IPEndPoint(ip, port) : null;
    }
}
