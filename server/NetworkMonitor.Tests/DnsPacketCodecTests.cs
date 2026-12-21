using System.Buffers.Binary;
using System.Text;
using NetworkMonitor.Core.Dns;
using NetworkMonitor.Core.Domain;
using Xunit;

namespace NetworkMonitor.Tests;

public sealed class DnsPacketCodecTests
{
    public static byte[] BuildQueryPacket(ushort txId, string domain, ushort qType = 1, bool recursionDesired = true)
    {
        using var ms = new MemoryStream();
        var header = new byte[12];
        BinaryPrimitives.WriteUInt16BigEndian(header.AsSpan(0, 2), txId);
        BinaryPrimitives.WriteUInt16BigEndian(header.AsSpan(2, 2), recursionDesired ? (ushort)0x0100 : (ushort)0x0000);
        BinaryPrimitives.WriteUInt16BigEndian(header.AsSpan(4, 2), 1);
        ms.Write(header);

        foreach (var label in domain.TrimEnd('.').Split('.'))
        {
            var bytes = Encoding.ASCII.GetBytes(label);
            ms.WriteByte((byte)bytes.Length);
            ms.Write(bytes);
        }
        ms.WriteByte(0);

        var footer = new byte[4];
        BinaryPrimitives.WriteUInt16BigEndian(footer.AsSpan(0, 2), qType);
        BinaryPrimitives.WriteUInt16BigEndian(footer.AsSpan(2, 2), 1); // IN
        ms.Write(footer);

        return ms.ToArray();
    }

    [Fact]
    public void TryParseQuery_ParsesValidAAndAaaaQueries()
    {
        var pkt = BuildQueryPacket(0xABCD, "Example.COM.", qType: 1);
        Assert.True(DnsPacketCodec.TryParseQuery(pkt, out var q));
        Assert.Equal(0xABCD, q.TransactionId);
        Assert.Equal("example.com", q.NormalizedDomain);
        Assert.Equal((ushort)1, q.QType);
        Assert.Equal("A", q.QTypeName);

        var aaaa = BuildQueryPacket(0x1234, "sub.test.org", qType: 28);
        Assert.True(DnsPacketCodec.TryParseQuery(aaaa, out var q2));
        Assert.Equal("AAAA", q2.QTypeName);
    }

    [Fact]
    public void TryParseQuery_RejectsMalformedAndLoopingPackets()
    {
        Assert.False(DnsPacketCodec.TryParseQuery([], out _));
        Assert.False(DnsPacketCodec.TryParseQuery(new byte[6], out _));

        // Self-referencing compression pointer loop at offset 12 -> 0xC00C
        var loop = new byte[18];
        BinaryPrimitives.WriteUInt16BigEndian(loop.AsSpan(4, 2), 1);
        BinaryPrimitives.WriteUInt16BigEndian(loop.AsSpan(12, 2), 0xC00C);
        Assert.False(DnsPacketCodec.TryParseQuery(loop, out _));

        // Truncated label length
        var trunc = new byte[15];
        BinaryPrimitives.WriteUInt16BigEndian(trunc.AsSpan(4, 2), 1);
        trunc[12] = 50;
        Assert.False(DnsPacketCodec.TryParseQuery(trunc, out _));

        // Multiple questions (qdCount > 1) rejected to prevent smuggling
        var multiQ = BuildQueryPacket(0x9999, "example.com");
        BinaryPrimitives.WriteUInt16BigEndian(multiQ.AsSpan(4, 2), 2);
        Assert.False(DnsPacketCodec.TryParseQuery(multiQ, out _));

        // Compression pointer jumping into DNS header (< 12) rejected
        var hdrPtr = new byte[18];
        BinaryPrimitives.WriteUInt16BigEndian(hdrPtr.AsSpan(4, 2), 1);
        BinaryPrimitives.WriteUInt16BigEndian(hdrPtr.AsSpan(12, 2), 0xC000);
        Assert.False(DnsPacketCodec.TryParseQuery(hdrPtr, out _));

        // Embedded dot or control character inside a single label rejected
        var badLabel = BuildQueryPacket(0x8888, "good.example.com");
        badLabel[13] = (byte)'.';
        Assert.False(DnsPacketCodec.TryParseQuery(badLabel, out _));
        badLabel[13] = 0x0A;
        Assert.False(DnsPacketCodec.TryParseQuery(badLabel, out _));
    }

    [Fact]
    public void ExtractMinimumTtlAndRewriteTxId_Work()
    {
        var query = BuildQueryPacket(0x1111, "example.com", 1);
        Assert.True(DnsPacketCodec.TryParseQuery(query, out var q));
        var resp = DnsPacketCodec.BuildBlockedResponse(query, q, BlockedResponseMode.ZeroIp, 42);
        Assert.Equal(42u, DnsPacketCodec.ExtractMinimumTtlSeconds(resp, fallbackSeconds: 30, minSeconds: 5, maxSeconds: 300));
        DnsPacketCodec.RewriteTransactionId(resp, 0xBEEF);
        Assert.Equal(0xBEEF, BinaryPrimitives.ReadUInt16BigEndian(resp.AsSpan(0, 2)));
    }

    [Fact]
    public void BuildBlockedResponse_ZeroIp_A_EncodesZeroIpv4With5sTtl()
    {
        var queryPkt = BuildQueryPacket(0x4242, "blocked.example.com", qType: 1);
        Assert.True(DnsPacketCodec.TryParseQuery(queryPkt, out var q));

        var resp = DnsPacketCodec.BuildBlockedResponse(queryPkt, q, BlockedResponseMode.ZeroIp, 5);
        Assert.Equal(0x4242, BinaryPrimitives.ReadUInt16BigEndian(resp.AsSpan(0, 2)));
        ushort flags = BinaryPrimitives.ReadUInt16BigEndian(resp.AsSpan(2, 2));
        Assert.True((flags & 0x8000) != 0); // QR=1
        Assert.Equal(0, flags & 0x0F); // NOERROR
        Assert.Equal((ushort)1, BinaryPrimitives.ReadUInt16BigEndian(resp.AsSpan(6, 2))); // ANCOUNT=1

        // TTL and IPv4 0.0.0.0 at end
        int ansOffset = q.QuestionEndOffset;
        Assert.Equal(5u, BinaryPrimitives.ReadUInt32BigEndian(resp.AsSpan(ansOffset + 6, 4)));
        Assert.Equal(4, BinaryPrimitives.ReadUInt16BigEndian(resp.AsSpan(ansOffset + 10, 2)));
        Assert.Equal(new byte[] { 0, 0, 0, 0 }, resp.AsSpan(ansOffset + 12, 4).ToArray());
    }

    [Fact]
    public void BuildBlockedResponse_ZeroIp_Aaaa_EncodesAllZeroIpv6()
    {
        var queryPkt = BuildQueryPacket(0x1111, "blocked.example.com", qType: 28);
        Assert.True(DnsPacketCodec.TryParseQuery(queryPkt, out var q));

        var resp = DnsPacketCodec.BuildBlockedResponse(queryPkt, q, BlockedResponseMode.ZeroIp, 5);
        int ansOffset = q.QuestionEndOffset;
        Assert.Equal(16, BinaryPrimitives.ReadUInt16BigEndian(resp.AsSpan(ansOffset + 10, 2)));
        Assert.All(resp.AsSpan(ansOffset + 12, 16).ToArray(), b => Assert.Equal(0, b));
    }

    [Fact]
    public void BuildBlockedResponse_ZeroIp_Https_ReturnsNoData()
    {
        var queryPkt = BuildQueryPacket(0x2222, "blocked.example.com", qType: 65);
        Assert.True(DnsPacketCodec.TryParseQuery(queryPkt, out var q));

        var resp = DnsPacketCodec.BuildBlockedResponse(queryPkt, q, BlockedResponseMode.ZeroIp, 5);
        Assert.Equal((ushort)0, BinaryPrimitives.ReadUInt16BigEndian(resp.AsSpan(6, 2)));
    }

    [Fact]
    public void BuildBlockedResponse_NxDomain_SetsRcode3()
    {
        var queryPkt = BuildQueryPacket(0x3333, "blocked.example.com", qType: 1);
        Assert.True(DnsPacketCodec.TryParseQuery(queryPkt, out var q));

        var resp = DnsPacketCodec.BuildBlockedResponse(queryPkt, q, BlockedResponseMode.NxDomain, 5);
        ushort flags = BinaryPrimitives.ReadUInt16BigEndian(resp.AsSpan(2, 2));
        Assert.Equal(3, flags & 0x0F); // NXDOMAIN
    }
}
