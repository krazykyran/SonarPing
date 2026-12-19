using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace SonarPing.Services.Network;

public sealed class NetworkAdapterInfo
{
    public required string Id { get; init; }
    public required string Name { get; init; }
    public required string Description { get; init; }
    public required IPAddress Address { get; init; }
    public required int PrefixLength { get; init; }
    public required NetworkInterfaceType InterfaceType { get; init; }

    public string DisplayLabel =>
        $"{Name} — {Address}/{PrefixLength}";

    public string Cidr => SubnetMath.ToNetworkCidr(Address, PrefixLength);

    public bool IsOnLink(IPAddress other)
    {
        if (other.AddressFamily != Address.AddressFamily)
        {
            return false;
        }

        return SubnetMath.IsInSubnet(other, Address, PrefixLength);
    }

    public static IReadOnlyList<NetworkAdapterInfo> EnumerateIPv4LanAdapters()
    {
        var list = new List<NetworkAdapterInfo>();
        foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (nic.OperationalStatus != OperationalStatus.Up)
            {
                continue;
            }

            if (nic.NetworkInterfaceType is NetworkInterfaceType.Loopback
                or NetworkInterfaceType.Tunnel
                or NetworkInterfaceType.Unknown)
            {
                continue;
            }

            // Prefer Ethernet / Wi-Fi; skip virtual-looking tunnels already filtered.
            var props = nic.GetIPProperties();
            foreach (var uni in props.UnicastAddresses)
            {
                if (uni.Address.AddressFamily != AddressFamily.InterNetwork)
                {
                    continue;
                }

                if (IPAddress.IsLoopback(uni.Address))
                {
                    continue;
                }

                var prefix = uni.PrefixLength;
                if (prefix is < 0 or > 32)
                {
                    // Older APIs may expose mask instead; derive when needed.
                    prefix = SubnetMath.MaskToPrefixLength(uni.IPv4Mask);
                }

                list.Add(new NetworkAdapterInfo
                {
                    Id = nic.Id + "|" + uni.Address,
                    Name = string.IsNullOrWhiteSpace(nic.Name) ? nic.Description : nic.Name,
                    Description = nic.Description,
                    Address = uni.Address,
                    PrefixLength = prefix,
                    InterfaceType = nic.NetworkInterfaceType
                });
            }
        }

        return list
            .OrderBy(a => a.InterfaceType == NetworkInterfaceType.Wireless80211 ? 1 : 0)
            .ThenBy(a => a.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }
}
