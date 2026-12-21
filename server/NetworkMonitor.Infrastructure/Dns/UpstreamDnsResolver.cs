using System.Buffers.Binary;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Security.Cryptography;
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
    ILogger<UpstreamDnsResolver> logger) : IUpstreamDnsResolver, IDisposable
{
    private const int MaxResponseBytes = 65_536;
    private static readonly MediaTypeHeaderValue DnsMessageType = new("application/dns-message");
    private readonly MemoryCache _cache = new(new MemoryCacheOptions { SizeLimit = 10_000 });

    public async Task<byte[]?> ResolveAsync(
        byte[] rawQuery,
        DnsQueryPacket parsedQuery,
        PolicySnapshot snapshot,
        CancellationToken cancellationToken = default)
    {
        var cacheKey = $"dns:{parsedQuery.NormalizedDomain}:{parsedQuery.QType}:{parsedQuery.QClass}";
        if (_cache.TryGetValue<byte[]>(cacheKey, out var cached) && cached is not null)
        {
            byte[] copy = (byte[])cached.Clone();
            DnsPacketCodec.RewriteTransactionId(copy, parsedQuery.TransactionId);
            return copy;
        }

        // Primary: DNS-over-HTTPS (by IP endpoints to avoid bootstrap deadlocks)
        byte[]? response = await TryDoHAsync(rawQuery, snapshot.UpstreamDoHServers, cancellationToken);

        // Fallback: plain UDP forwarding with randomized TxID and strict response validation
        response ??= await TryUdpFallbackAsync(rawQuery, parsedQuery, snapshot.UpstreamUdpServers, cancellationToken);

        if (response is null)
            return null;

        if (IsCacheableResponse(response))
        {
            uint ttl = DnsPacketCodec.ExtractMinimumTtlSeconds(response, fallbackSeconds: 30, minSeconds: 5, maxSeconds: 300);
            _cache.Set(cacheKey, (byte[])response.Clone(), new MemoryCacheEntryOptions
            {
                AbsoluteExpirationRelativeToNow = TimeSpan.FromSeconds(ttl),
                Size = 1
            });
        }

        DnsPacketCodec.RewriteTransactionId(response, parsedQuery.TransactionId);
        return response;
    }

    public static bool IsCacheableResponse(ReadOnlySpan<byte> response)
    {
        if (response.Length < 12) return false;
        ushort flags = BinaryPrimitives.ReadUInt16BigEndian(response.Slice(2, 2));
        bool isResponse = (flags & 0x8000) != 0;
        bool isTruncated = (flags & 0x0200) != 0;
        int rcode = flags & 0x0F;
        return isResponse && !isTruncated && rcode is 0 or 3;
    }

    public static bool IsValidUdpResponse(
        ReadOnlySpan<byte> response,
        IPEndPoint actualSender,
        IPEndPoint expectedSender,
        ushort expectedTxId,
        DnsQueryPacket expectedQuery)
    {
        if (!actualSender.Address.Equals(expectedSender.Address) || actualSender.Port != expectedSender.Port)
            return false;

        if (response.Length < 12)
            return false;

        ushort txId = BinaryPrimitives.ReadUInt16BigEndian(response[..2]);
        if (txId != expectedTxId)
            return false;

        ushort flags = BinaryPrimitives.ReadUInt16BigEndian(response.Slice(2, 2));
        if ((flags & 0x8000) == 0) // QR must be 1 (response)
            return false;

        ushort qdCount = BinaryPrimitives.ReadUInt16BigEndian(response.Slice(4, 2));
        if (qdCount != 1)
            return false;

        if (!DnsPacketCodec.TryReadQuestion(response, out var respDomain, out var respQType, out var respQClass))
            return false;

        return string.Equals(PolicyEvaluator.NormalizeDomain(respDomain), expectedQuery.NormalizedDomain, StringComparison.Ordinal)
               && respQType == expectedQuery.QType
               && respQClass == expectedQuery.QClass;
    }

    private async Task<byte[]?> TryDoHAsync(byte[] rawQuery, IReadOnlyList<string> endpoints, CancellationToken ct)
    {
        if (endpoints.Count == 0) return null;
        var client = httpClientFactory.CreateClient("DoH");

        foreach (var endpoint in endpoints)
        {
            if (!Uri.TryCreate(endpoint, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps)
            {
                logger.LogWarning("Ignoring non-HTTPS DoH upstream endpoint: {Endpoint}", endpoint);
                continue;
            }

            try
            {
                using var req = new HttpRequestMessage(HttpMethod.Post, uri)
                {
                    Content = new ByteArrayContent(rawQuery)
                };
                req.Content.Headers.ContentType = DnsMessageType;
                req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/dns-message"));

                using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                cts.CancelAfter(TimeSpan.FromSeconds(3));

                using var res = await client.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, cts.Token);
                if (!res.IsSuccessStatusCode)
                    continue;

                if (res.Content.Headers.ContentLength is > MaxResponseBytes)
                    continue;

                var bytes = await ReadBoundedAsync(res.Content, MaxResponseBytes, cts.Token);
                if (bytes is not null && bytes.Length >= 12)
                    return bytes;
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                logger.LogDebug(ex, "DoH upstream {Endpoint} failed, trying next.", endpoint);
            }
        }

        return null;
    }

    private static ushort GenerateTransactionId()
    {
        Span<byte> txBuf = stackalloc byte[2];
        RandomNumberGenerator.Fill(txBuf);
        return BinaryPrimitives.ReadUInt16BigEndian(txBuf);
    }

    private async Task<byte[]?> TryUdpFallbackAsync(byte[] rawQuery, DnsQueryPacket parsedQuery, IReadOnlyList<string> servers, CancellationToken ct)
    {
        foreach (var server in servers)
        {
            try
            {
                var endpoint = ParseHostPort(server, 53);
                if (endpoint is null) continue;

                ushort outboundTxId = GenerateTransactionId();
                var outboundQuery = (byte[])rawQuery.Clone();
                DnsPacketCodec.RewriteTransactionId(outboundQuery, outboundTxId);

                using var udp = new UdpClient(endpoint.AddressFamily);
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                cts.CancelAfter(TimeSpan.FromSeconds(2));

                await udp.SendAsync(outboundQuery, endpoint, cts.Token);

                while (!cts.IsCancellationRequested)
                {
                    var result = await udp.ReceiveAsync(cts.Token);
                    if (IsValidUdpResponse(result.Buffer, result.RemoteEndPoint, endpoint, outboundTxId, parsedQuery))
                        return result.Buffer;

                    logger.LogDebug("Rejected unexpected UDP DNS response from {Remote}", result.RemoteEndPoint);
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                logger.LogDebug(ex, "UDP upstream {Server} failed, trying next.", server);
            }
        }

        return null;
    }

    private static async Task<byte[]?> ReadBoundedAsync(HttpContent content, int maxBytes, CancellationToken ct)
    {
        await using var stream = await content.ReadAsStreamAsync(ct);
        using var ms = new MemoryStream();
        var buffer = new byte[4096];
        int total = 0;
        while (true)
        {
            int read = await stream.ReadAsync(buffer, ct);
            if (read == 0) break;
            total += read;
            if (total > maxBytes)
                return null;
            ms.Write(buffer, 0, read);
        }
        return ms.ToArray();
    }

    private static IPEndPoint? ParseHostPort(string raw, int defaultPort)
    {
        var trimmed = raw.Trim();
        int port = defaultPort;
        string host = trimmed;

        if (trimmed.Contains(':') && !trimmed.StartsWith('['))
        {
            var lastColon = trimmed.LastIndexOf(':');
            if (int.TryParse(trimmed[(lastColon + 1)..], out var parsedPort) && parsedPort is > 0 and <= 65535)
            {
                host = trimmed[..lastColon];
                port = parsedPort;
            }
        }
        else if (trimmed.StartsWith('['))
        {
            var endBracket = trimmed.IndexOf(']');
            if (endBracket > 1)
            {
                host = trimmed[1..endBracket];
                if (endBracket + 2 < trimmed.Length && trimmed[endBracket + 1] == ':'
                    && int.TryParse(trimmed[(endBracket + 2)..], out var parsedPort) && parsedPort is > 0 and <= 65535)
                {
                    port = parsedPort;
                }
            }
        }

        return IPAddress.TryParse(host, out var ip) ? new IPEndPoint(ip, port) : null;
    }

    public void Dispose() => _cache.Dispose();
}
