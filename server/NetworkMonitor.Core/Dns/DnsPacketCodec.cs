using System.Buffers.Binary;
using System.Text;
using NetworkMonitor.Core.Domain;
using NetworkMonitor.Core.Policy;

namespace NetworkMonitor.Core.Dns;

public sealed record DnsQueryPacket(
    ushort TransactionId,
    ushort Flags,
    string Domain,
    string NormalizedDomain,
    ushort QType,
    ushort QClass,
    int QuestionEndOffset)
{
    public string QTypeName => QType switch
    {
        1 => "A",
        2 => "NS",
        5 => "CNAME",
        6 => "SOA",
        12 => "PTR",
        15 => "MX",
        16 => "TXT",
        28 => "AAAA",
        33 => "SRV",
        64 => "SVCB",
        65 => "HTTPS",
        255 => "ANY",
        _ => $"TYPE{QType}"
    };
}

public static class DnsPacketCodec
{
    private const int HeaderSize = 12;
    private const int MaxPointerJumps = 16;

    public static bool TryParseQuery(ReadOnlySpan<byte> packet, out DnsQueryPacket query)
    {
        query = null!;
        if (packet.Length < HeaderSize)
            return false;

        ushort txId = BinaryPrimitives.ReadUInt16BigEndian(packet[..2]);
        ushort flags = BinaryPrimitives.ReadUInt16BigEndian(packet.Slice(2, 2));
        ushort qdCount = BinaryPrimitives.ReadUInt16BigEndian(packet.Slice(4, 2));

        // QR bit must be 0 (query) and must have strictly one question to prevent question smuggling
        if ((flags & 0x8000) != 0 || qdCount != 1)
            return false;

        if (!TryReadName(packet, HeaderSize, out string domain, out int nextOffset, strictQueryName: true))
            return false;

        if (nextOffset + 4 > packet.Length)
            return false;

        ushort qType = BinaryPrimitives.ReadUInt16BigEndian(packet.Slice(nextOffset, 2));
        ushort qClass = BinaryPrimitives.ReadUInt16BigEndian(packet.Slice(nextOffset + 2, 2));

        query = new DnsQueryPacket(
            txId,
            flags,
            domain,
            PolicyEvaluator.NormalizeDomain(domain),
            qType,
            qClass,
            nextOffset + 4);
        return true;
    }

    public static bool TryReadQuestion(ReadOnlySpan<byte> packet, out string domain, out ushort qType, out ushort qClass)
    {
        domain = string.Empty;
        qType = 0;
        qClass = 0;
        if (packet.Length < HeaderSize)
            return false;

        ushort qdCount = BinaryPrimitives.ReadUInt16BigEndian(packet.Slice(4, 2));
        if (qdCount != 1)
            return false;

        if (!TryReadName(packet, HeaderSize, out domain, out int nextOffset, strictQueryName: true))
            return false;

        if (nextOffset + 4 > packet.Length)
            return false;

        qType = BinaryPrimitives.ReadUInt16BigEndian(packet.Slice(nextOffset, 2));
        qClass = BinaryPrimitives.ReadUInt16BigEndian(packet.Slice(nextOffset + 2, 2));
        return true;
    }

    public static byte[] BuildBlockedResponse(
        ReadOnlySpan<byte> requestPacket,
        DnsQueryPacket query,
        BlockedResponseMode mode,
        uint ttlSeconds = 5)
    {
        bool recursionDesired = (query.Flags & 0x0100) != 0;
        int questionLen = query.QuestionEndOffset - HeaderSize;
        if (questionLen <= 0 || query.QuestionEndOffset > requestPacket.Length)
            return BuildServFailResponse(requestPacket);

        ReadOnlySpan<byte> questionSection = requestPacket.Slice(HeaderSize, questionLen);

        if (mode == BlockedResponseMode.NxDomain)
        {
            byte[] response = new byte[HeaderSize + questionLen];
            WriteHeader(response, query.TransactionId, recursionDesired, rcode: 3, qdCount: 1, anCount: 0);
            questionSection.CopyTo(response.AsSpan(HeaderSize));
            return response;
        }

        // ZeroIp mode: A -> 0.0.0.0, AAAA -> ::, others -> NOERROR NODATA
        int answerLength = query.QType switch
        {
            1 => 16,  // PTR(2) + TYPE(2) + CLASS(2) + TTL(4) + RDLEN(2) + IPv4(4)
            28 => 28, // PTR(2) + TYPE(2) + CLASS(2) + TTL(4) + RDLEN(2) + IPv6(16)
            _ => 0
        };

        byte[] zeroResp = new byte[HeaderSize + questionLen + answerLength];
        ushort anCount = answerLength > 0 ? (ushort)1 : (ushort)0;
        WriteHeader(zeroResp, query.TransactionId, recursionDesired, rcode: 0, qdCount: 1, anCount: anCount);
        questionSection.CopyTo(zeroResp.AsSpan(HeaderSize));

        if (answerLength > 0)
        {
            int pos = HeaderSize + questionLen;
            // Compression pointer to question QNAME at offset 12 (0xC00C)
            BinaryPrimitives.WriteUInt16BigEndian(zeroResp.AsSpan(pos, 2), 0xC00C);
            BinaryPrimitives.WriteUInt16BigEndian(zeroResp.AsSpan(pos + 2, 2), query.QType);
            BinaryPrimitives.WriteUInt16BigEndian(zeroResp.AsSpan(pos + 4, 2), query.QClass == 0 ? (ushort)1 : query.QClass);
            BinaryPrimitives.WriteUInt32BigEndian(zeroResp.AsSpan(pos + 6, 4), ttlSeconds);
            ushort rdLen = query.QType == 1 ? (ushort)4 : (ushort)16;
            BinaryPrimitives.WriteUInt16BigEndian(zeroResp.AsSpan(pos + 10, 2), rdLen);
            // Remaining bytes are already zeroed (0.0.0.0 or ::)
        }

        return zeroResp;
    }

    public static byte[] BuildServFailResponse(ReadOnlySpan<byte> requestPacket)
    {
        byte[] response = new byte[HeaderSize];
        ushort txId = requestPacket.Length >= 2 ? BinaryPrimitives.ReadUInt16BigEndian(requestPacket[..2]) : (ushort)0;
        bool rd = requestPacket.Length >= 4 && (BinaryPrimitives.ReadUInt16BigEndian(requestPacket.Slice(2, 2)) & 0x0100) != 0;
        WriteHeader(response, txId, rd, rcode: 2, qdCount: 0, anCount: 0);
        return response;
    }

    public static void RewriteTransactionId(byte[] packet, ushort transactionId)
    {
        if (packet.Length >= 2)
            BinaryPrimitives.WriteUInt16BigEndian(packet.AsSpan(0, 2), transactionId);
    }

    public static uint ExtractMinimumTtlSeconds(ReadOnlySpan<byte> responsePacket, uint fallbackSeconds = 30, uint minSeconds = 5, uint maxSeconds = 300)
    {
        if (responsePacket.Length < HeaderSize)
            return fallbackSeconds;

        ushort qdCount = BinaryPrimitives.ReadUInt16BigEndian(responsePacket.Slice(4, 2));
        ushort anCount = BinaryPrimitives.ReadUInt16BigEndian(responsePacket.Slice(6, 2));
        if (anCount == 0)
            return Math.Clamp(fallbackSeconds, minSeconds, maxSeconds);

        int offset = HeaderSize;
        for (int i = 0; i < qdCount; i++)
        {
            if (!TryReadName(responsePacket, offset, out _, out offset) || offset + 4 > responsePacket.Length)
                return fallbackSeconds;
            offset += 4;
        }

        uint? minTtl = null;
        for (int i = 0; i < anCount; i++)
        {
            if (!TryReadName(responsePacket, offset, out _, out offset) || offset + 10 > responsePacket.Length)
                break;

            uint ttl = BinaryPrimitives.ReadUInt32BigEndian(responsePacket.Slice(offset + 4, 4));
            ushort rdLen = BinaryPrimitives.ReadUInt16BigEndian(responsePacket.Slice(offset + 8, 2));
            offset += 10 + rdLen;
            if (offset > responsePacket.Length)
                break;

            minTtl = minTtl.HasValue ? Math.Min(minTtl.Value, ttl) : ttl;
        }

        return Math.Clamp(minTtl ?? fallbackSeconds, minSeconds, maxSeconds);
    }

    private static void WriteHeader(byte[] buffer, ushort txId, bool recursionDesired, byte rcode, ushort qdCount, ushort anCount)
    {
        BinaryPrimitives.WriteUInt16BigEndian(buffer.AsSpan(0, 2), txId);
        // QR=1, AA=1, RA=1, RD mirrored
        ushort flags = (ushort)(0x8480 | (recursionDesired ? 0x0100 : 0) | (rcode & 0x0F));
        BinaryPrimitives.WriteUInt16BigEndian(buffer.AsSpan(2, 2), flags);
        BinaryPrimitives.WriteUInt16BigEndian(buffer.AsSpan(4, 2), qdCount);
        BinaryPrimitives.WriteUInt16BigEndian(buffer.AsSpan(6, 2), anCount);
        BinaryPrimitives.WriteUInt16BigEndian(buffer.AsSpan(8, 2), 0);
        BinaryPrimitives.WriteUInt16BigEndian(buffer.AsSpan(10, 2), 0);
    }

    private static bool TryReadName(ReadOnlySpan<byte> packet, int startOffset, out string name, out int endOffset, bool strictQueryName = false)
    {
        name = string.Empty;
        endOffset = startOffset;

        if (startOffset < 0 || startOffset >= packet.Length)
            return false;

        var sb = new StringBuilder(64);
        int offset = startOffset;
        int jumps = 0;
        bool jumped = false;

        while (true)
        {
            if (offset >= packet.Length)
                return false;

            byte len = packet[offset];

            if (len == 0)
            {
                if (!jumped)
                    endOffset = offset + 1;
                break;
            }

            if ((len & 0xC0) == 0xC0)
            {
                if (offset + 1 >= packet.Length)
                    return false;

                if (++jumps > MaxPointerJumps)
                    return false;

                int pointer = ((len & 0x3F) << 8) | packet[offset + 1];
                if (pointer < HeaderSize || pointer >= packet.Length || (strictQueryName && pointer >= offset))
                    return false;

                if (!jumped)
                {
                    endOffset = offset + 2;
                    jumped = true;
                }

                offset = pointer;
                continue;
            }

            // Reserved label types (01 or 10) are invalid
            if ((len & 0xC0) != 0)
                return false;

            offset++;
            if (offset + len > packet.Length)
                return false;

            if (sb.Length > 0)
                sb.Append('.');

            if (sb.Length + len > 255)
                return false;

            var labelBytes = packet.Slice(offset, len);
            if (strictQueryName)
            {
                foreach (byte b in labelBytes)
                {
                    if (b <= 0x20 || b >= 0x7F || b == '.')
                        return false;
                }
            }

            sb.Append(Encoding.ASCII.GetString(labelBytes));
            offset += len;
        }

        name = sb.ToString();
        return true;
    }
}
