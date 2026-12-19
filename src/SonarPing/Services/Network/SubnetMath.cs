using System.Net;
using System.Net.Sockets;

namespace SonarPing.Services.Network;

public static class SubnetMath
{
    public static int MaskToPrefixLength(IPAddress? mask)
    {
        if (mask is null || mask.AddressFamily != AddressFamily.InterNetwork)
        {
            return 24;
        }

        var bytes = mask.GetAddressBytes();
        var bits = 0;
        foreach (var b in bytes)
        {
            bits += BitCount(b);
        }

        return bits;
    }

    public static string ToNetworkCidr(IPAddress address, int prefixLength)
    {
        prefixLength = Math.Clamp(prefixLength, 0, 32);
        var network = GetNetworkAddress(address, prefixLength);
        return $"{network}/{prefixLength}";
    }

    public static IPAddress GetNetworkAddress(IPAddress address, int prefixLength)
    {
        var bytes = address.GetAddressBytes();
        var mask = PrefixToMaskBytes(prefixLength);
        for (var i = 0; i < 4; i++)
        {
            bytes[i] = (byte)(bytes[i] & mask[i]);
        }

        return new IPAddress(bytes);
    }

    public static IPAddress GetBroadcastAddress(IPAddress address, int prefixLength)
    {
        prefixLength = Math.Clamp(prefixLength, 0, 32);
        var bytes = address.GetAddressBytes();
        var mask = PrefixToMaskBytes(prefixLength);
        for (var i = 0; i < 4; i++)
        {
            bytes[i] = (byte)(bytes[i] | (byte)~mask[i]);
        }

        return new IPAddress(bytes);
    }

    public static bool IsInSubnet(IPAddress address, IPAddress networkOrHost, int prefixLength)
    {
        if (address.AddressFamily != AddressFamily.InterNetwork
            || networkOrHost.AddressFamily != AddressFamily.InterNetwork)
        {
            return false;
        }

        var net = GetNetworkAddress(networkOrHost, prefixLength).GetAddressBytes();
        var addr = address.GetAddressBytes();
        var mask = PrefixToMaskBytes(prefixLength);
        for (var i = 0; i < 4; i++)
        {
            if ((addr[i] & mask[i]) != (net[i] & mask[i]))
            {
                return false;
            }
        }

        return true;
    }

    public static bool TryParseCidrOrHost(string text, out IPAddress networkOrHost, out int prefixLength, out string? error)
    {
        networkOrHost = IPAddress.None;
        prefixLength = 32;
        error = null;

        if (string.IsNullOrWhiteSpace(text))
        {
            error = "Enter a subnet (e.g. 192.168.1.0/24) or host IP.";
            return false;
        }

        var trimmed = text.Trim();
        var slash = trimmed.IndexOf('/');
        string ipPart;
        if (slash >= 0)
        {
            ipPart = trimmed[..slash].Trim();
            if (!int.TryParse(trimmed[(slash + 1)..].Trim(), out prefixLength) || prefixLength is < 0 or > 32)
            {
                error = "Prefix length must be 0–32.";
                return false;
            }
        }
        else
        {
            ipPart = trimmed;
            prefixLength = 32;
        }

        if (!IPAddress.TryParse(ipPart, out var ip) || ip.AddressFamily != AddressFamily.InterNetwork)
        {
            error = "IPv4 address required.";
            return false;
        }

        networkOrHost = GetNetworkAddress(ip, prefixLength);
        // Preserve single-host intent: if user typed a host without /prefix, keep that host as /32.
        if (slash < 0)
        {
            networkOrHost = ip;
            prefixLength = 32;
        }

        return true;
    }

    /// <summary>Host addresses to probe (excludes network &amp; broadcast for prefix ≤ 30).</summary>
    public static IReadOnlyList<IPAddress> ExpandHosts(IPAddress networkOrHost, int prefixLength)
    {
        prefixLength = Math.Clamp(prefixLength, 0, 32);
        if (prefixLength >= 31)
        {
            if (prefixLength == 32)
            {
                return [networkOrHost];
            }

            // /31: both addresses are usable (RFC 3021).
            var net = GetNetworkAddress(networkOrHost, 31);
            var b = net.GetAddressBytes();
            var a0 = new IPAddress(b);
            b[3] = (byte)(b[3] | 0x01);
            var a1 = new IPAddress(b);
            return [a0, a1];
        }

        var network = GetNetworkAddress(networkOrHost, prefixLength);
        var broadcast = GetBroadcastAddress(networkOrHost, prefixLength);
        var start = ToUInt32(network) + 1;
        var end = ToUInt32(broadcast) - 1;
        if (end < start)
        {
            return [];
        }

        var count = end - start + 1;
        var list = new List<IPAddress>((int)Math.Min(count, int.MaxValue));
        for (var v = start; v <= end; v++)
        {
            list.Add(FromUInt32(v));
        }

        return list;
    }

    public static long HostCount(IPAddress networkOrHost, int prefixLength)
    {
        prefixLength = Math.Clamp(prefixLength, 0, 32);
        if (prefixLength >= 31)
        {
            return prefixLength == 32 ? 1 : 2;
        }

        var hostBits = 32 - prefixLength;
        var total = 1L << hostBits;
        return Math.Max(0, total - 2);
    }

    public static uint ToUInt32(IPAddress address)
    {
        var b = address.GetAddressBytes();
        return ((uint)b[0] << 24) | ((uint)b[1] << 16) | ((uint)b[2] << 8) | b[3];
    }

    public static IPAddress FromUInt32(uint value) =>
        new([(byte)(value >> 24), (byte)(value >> 16), (byte)(value >> 8), (byte)value]);

    public static int CompareIp(IPAddress a, IPAddress b) => ToUInt32(a).CompareTo(ToUInt32(b));

    private static byte[] PrefixToMaskBytes(int prefixLength)
    {
        prefixLength = Math.Clamp(prefixLength, 0, 32);
        var mask = prefixLength == 0 ? 0u : uint.MaxValue << (32 - prefixLength);
        return
        [
            (byte)(mask >> 24),
            (byte)(mask >> 16),
            (byte)(mask >> 8),
            (byte)mask
        ];
    }

    private static int BitCount(byte value)
    {
        var n = 0;
        while (value != 0)
        {
            n += value & 1;
            value >>= 1;
        }

        return n;
    }
}
