namespace SonarPing.Models;

public sealed class HostConfig
{
    public Guid Id { get; set; } = Guid.NewGuid();

    public string DisplayName { get; set; } = string.Empty;

    /// <summary>Hostname, IP address, or full URL (for HTTP/S probes).</summary>
    public string Address { get; set; } = "8.8.8.8";

    public ProbeType ProbeType { get; set; } = ProbeType.Icmp;

    /// <summary>Optional target port for TCP (443), DNS (53), NTP (123), SNMPv2c (161).</summary>
    public int? Port { get; set; }

    /// <summary>DNS query domain name (e.g. example.com) for DNS probes.</summary>
    public string? QueryName { get; set; }

    /// <summary>DNS record type ("A" or "AAAA") for DNS probes.</summary>
    public string? DnsRecordType { get; set; } = "A";

    /// <summary>SNMPv2c community string (default "public").</summary>
    public string? SnmpCommunity { get; set; } = "public";

    /// <summary>SNMPv2c target OID (default sysUpTime.0).</summary>
    public string? SnmpOid { get; set; } = "1.3.6.1.2.1.1.3.0";

    /// <summary>HTTP method ("HEAD" or "GET") for HTTP/S probes.</summary>
    public string? HttpMethod { get; set; } = "HEAD";

    public int? HttpExpectedStatusMin { get; set; } = 200;

    public int? HttpExpectedStatusMax { get; set; } = 399;

    public bool HttpIgnoreTlsErrors { get; set; }

    /// <summary>gRPC probe mode: "StarlinkDishy" (default) or "HealthCheck".</summary>
    public string? GrpcMode { get; set; } = "StarlinkDishy";

    /// <summary>gRPC method path (default Starlink Dishy /SpaceX.API.Device.Device/Handle).</summary>
    public string? GrpcMethod { get; set; } = "/SpaceX.API.Device.Device/Handle";

    /// <summary>Optional service name for standard grpc.health.v1.Health/Check probes.</summary>
    public string? GrpcServiceName { get; set; }

    /// <summary>Use HTTPS/TLS for gRPC (false = plaintext HTTP/2 h2c, required for Starlink Dishy 192.168.100.1:9200).</summary>
    public bool GrpcUseTls { get; set; }

    public bool GrpcIgnoreTlsErrors { get; set; }

    public int IntervalSeconds { get; set; } = 5;

    public int TimeoutMs { get; set; } = 3000;

    public int WarningThresholdMs { get; set; } = 200;

    public bool IsEnabled { get; set; } = true;

    public bool IsCharted { get; set; } = true;

    public string EffectiveName =>
        string.IsNullOrWhiteSpace(DisplayName) ? Address : DisplayName.Trim();

    public int EffectivePort =>
        Port is > 0 and <= 65535
            ? Port.Value
            : ProbeTypeInfo.GetDefaultPort(ProbeType) ?? 0;

    public HostConfig Clone() => new()
    {
        Id = Id,
        DisplayName = DisplayName,
        Address = Address,
        ProbeType = ProbeType,
        Port = Port,
        QueryName = QueryName,
        DnsRecordType = DnsRecordType,
        SnmpCommunity = SnmpCommunity,
        SnmpOid = SnmpOid,
        HttpMethod = HttpMethod,
        HttpExpectedStatusMin = HttpExpectedStatusMin,
        HttpExpectedStatusMax = HttpExpectedStatusMax,
        HttpIgnoreTlsErrors = HttpIgnoreTlsErrors,
        GrpcMode = GrpcMode,
        GrpcMethod = GrpcMethod,
        GrpcServiceName = GrpcServiceName,
        GrpcUseTls = GrpcUseTls,
        GrpcIgnoreTlsErrors = GrpcIgnoreTlsErrors,
        IntervalSeconds = IntervalSeconds,
        TimeoutMs = TimeoutMs,
        WarningThresholdMs = WarningThresholdMs,
        IsEnabled = IsEnabled,
        IsCharted = IsCharted
    };
}
