using System.Net;
using System.Net.Sockets;

namespace NetworkMonitor.Core.Policy;

public static class IpValidation
{
    public static bool TryNormalizeClientIp(string? raw, out string? normalized, out string? error)
    {
        normalized = null;
        error = null;

        if (string.IsNullOrWhiteSpace(raw))
            return true;

        var trimmed = raw.Trim();
        if (!IPAddress.TryParse(trimmed, out var parsed))
        {
            error = $"Invalid IP address '{trimmed}'.";
            return false;
        }

        if (parsed.IsIPv4MappedToIPv6)
            parsed = parsed.MapToIPv4();

        if (IPAddress.IsLoopback(parsed)
            || parsed.Equals(IPAddress.Any)
            || parsed.Equals(IPAddress.IPv6Any)
            || parsed.Equals(IPAddress.Broadcast)
            || parsed.IsIPv6Multicast)
        {
            error = $"Reserved or loopback IP address '{parsed}' cannot be assigned to a device.";
            return false;
        }

        if (parsed.AddressFamily == AddressFamily.InterNetwork)
        {
            var bytes = parsed.GetAddressBytes();
            // Reject 0.0.0.0/8 ("this host"), 224.0.0.0/4 (multicast), and 240.0.0.0/4 (reserved)
            if (bytes[0] == 0 || bytes[0] is >= 224)
            {
                error = $"Reserved or multicast IP address '{parsed}' cannot be assigned to a device.";
                return false;
            }
        }

        normalized = parsed.ToString();
        return true;
    }

    public static bool IsNetBirdCgnatIp(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6)
            address = address.MapToIPv4();

        if (address.AddressFamily != AddressFamily.InterNetwork)
            return false;

        var b = address.GetAddressBytes();
        return b[0] == 100 && b[1] is >= 64 and <= 127;
    }

    public static bool IsPrivateOrMeshIp(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6)
            address = address.MapToIPv4();

        if (IPAddress.IsLoopback(address))
            return false;

        if (address.AddressFamily == AddressFamily.InterNetwork)
        {
            var b = address.GetAddressBytes();
            // RFC1918: 10/8, 172.16/12, 192.168/16; CGNAT/NetBird: 100.64/10; Link-local: 169.254/16
            return b[0] == 10
                || (b[0] == 172 && b[1] is >= 16 and <= 31)
                || (b[0] == 192 && b[1] == 168)
                || (b[0] == 100 && b[1] is >= 64 and <= 127)
                || (b[0] == 169 && b[1] == 254);
        }

        if (address.AddressFamily == AddressFamily.InterNetworkV6)
        {
            var b = address.GetAddressBytes();
            // ULA fc00::/7 or link-local fe80::/10
            return (b[0] & 0xFE) == 0xFC || (b[0] == 0xFE && (b[1] & 0xC0) == 0x80);
        }

        return false;
    }
}
