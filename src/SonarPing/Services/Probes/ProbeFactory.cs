using SonarPing.Models;

namespace SonarPing.Services.Probes;

public sealed class ProbeFactory
{
    private readonly Dictionary<ProbeType, IProbe> _probes;

    public ProbeFactory()
    {
        IProbe[] all =
        [
            new IcmpProbe(),
            new TcpProbe(ProbeType.Tcp),
            new DnsProbe(),
            new NtpProbe(),
            new SnmpV2cProbe(),
            new HttpProbe(),
            new GrpcProbe(),
            new TcpProbe(ProbeType.Ssh),
            new TcpProbe(ProbeType.Telnet)
        ];
        _probes = all.ToDictionary(p => p.Type);
    }

    public IProbe Get(ProbeType type) =>
        _probes.TryGetValue(type, out var probe) ? probe : _probes[ProbeType.Icmp];
}
