using System.Text.Json.Serialization;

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

    /// <summary>DNS query domain name (e.g. google.com) for DNS probes.</summary>
    public string? QueryName { get; set; }

    /// <summary>DNS record type ("A" or "AAAA") for DNS probes.</summary>
    public string? DnsRecordType { get; set; }

    /// <summary>SNMPv2c community string (default "public").</summary>
    public string? SnmpCommunity { get; set; }

    /// <summary>SNMPv2c target OID (default sysUpTime.0).</summary>
    public string? SnmpOid { get; set; }

    /// <summary>HTTP method ("HEAD" or "GET") for HTTP/S probes.</summary>
    public string? HttpMethod { get; set; }

    public int? HttpExpectedStatusMin { get; set; }

    public int? HttpExpectedStatusMax { get; set; }

    public bool? HttpIgnoreTlsErrors { get; set; }

    /// <summary>gRPC probe mode: "StarlinkDishyPop" (default) or "HealthCheck".</summary>
    public string? GrpcMode { get; set; }

    /// <summary>gRPC method path (default Starlink Dishy /SpaceX.API.Device.Device/Handle).</summary>
    public string? GrpcMethod { get; set; }

    /// <summary>Optional service name for standard grpc.health.v1.Health/Check probes.</summary>
    public string? GrpcServiceName { get; set; }

    /// <summary>Use HTTPS/TLS for gRPC (false = plaintext HTTP/2 h2c, required for Starlink Dishy 192.168.100.1:9200).</summary>
    public bool? GrpcUseTls { get; set; }

    public bool? GrpcIgnoreTlsErrors { get; set; }

    public int IntervalSeconds { get; set; } = 5;

    public int TimeoutMs { get; set; } = 3000;

    public int WarningThresholdMs { get; set; } = 200;

    public bool ShowWarningThresholdLine { get; set; } = true;

    public bool IsEnabled { get; set; } = true;

    public bool IsCharted { get; set; } = true;

    [JsonIgnore]
    public string EffectiveName =>
        string.IsNullOrWhiteSpace(DisplayName) ? Address : DisplayName.Trim();

    [JsonIgnore]
    public int EffectivePort =>
        Port is > 0 and <= 65535
            ? Port.Value
            : ProbeTypeInfo.GetDefaultPort(ProbeType) ?? 0;

    /// <summary>
    /// Clears protocol fields that do not apply to <see cref="ProbeType"/> (so they are
    /// omitted from JSON via <c>WhenWritingNull</c>) and ensures every relevant field for
    /// the active protocol is populated with its explicit value or default.
    /// </summary>
    public void NormalizeProbeSettings()
    {
        var defaultPort = ProbeTypeInfo.GetDefaultPort(ProbeType);
        Port = defaultPort is int dp
            ? (Port is > 0 and <= 65535 ? Port.Value : dp)
            : null;

        if (ProbeType == ProbeType.Dns)
        {
            QueryName = string.IsNullOrWhiteSpace(QueryName) ? "google.com" : QueryName.Trim();
            DnsRecordType = string.Equals(DnsRecordType, "AAAA", StringComparison.OrdinalIgnoreCase) ? "AAAA" : "A";
        }
        else
        {
            QueryName = null;
            DnsRecordType = null;
        }

        if (ProbeType == ProbeType.SnmpV2c)
        {
            SnmpCommunity = string.IsNullOrWhiteSpace(SnmpCommunity) ? "public" : SnmpCommunity.Trim();
            SnmpOid = string.IsNullOrWhiteSpace(SnmpOid) ? "1.3.6.1.2.1.1.3.0" : SnmpOid.Trim();
        }
        else
        {
            SnmpCommunity = null;
            SnmpOid = null;
        }

        if (ProbeType == ProbeType.Http)
        {
            HttpMethod = string.Equals(HttpMethod, "GET", StringComparison.OrdinalIgnoreCase) ? "GET" : "HEAD";
            HttpExpectedStatusMin = Math.Clamp(HttpExpectedStatusMin ?? 200, 100, 599);
            HttpExpectedStatusMax = Math.Clamp(HttpExpectedStatusMax ?? 399, 100, 599);
            HttpIgnoreTlsErrors ??= false;
        }
        else
        {
            HttpMethod = null;
            HttpExpectedStatusMin = null;
            HttpExpectedStatusMax = null;
            HttpIgnoreTlsErrors = null;
        }

        if (ProbeType == ProbeType.Grpc)
        {
            var isHealth = string.Equals(GrpcMode, "HealthCheck", StringComparison.OrdinalIgnoreCase);
            // Legacy "StarlinkDishy" normalizes to StarlinkDishyPop on save/load.
            GrpcMode = isHealth ? "HealthCheck" : "StarlinkDishyPop";
            GrpcMethod = string.IsNullOrWhiteSpace(GrpcMethod)
                ? (isHealth ? "/grpc.health.v1.Health/Check" : "/SpaceX.API.Device.Device/Handle")
                : GrpcMethod.Trim();
            GrpcServiceName = isHealth && !string.IsNullOrWhiteSpace(GrpcServiceName)
                ? GrpcServiceName.Trim()
                : null;
            GrpcUseTls ??= false;
            GrpcIgnoreTlsErrors = GrpcUseTls == true && GrpcIgnoreTlsErrors == true;
        }
        else
        {
            GrpcMode = null;
            GrpcMethod = null;
            GrpcServiceName = null;
            GrpcUseTls = null;
            GrpcIgnoreTlsErrors = null;
        }
    }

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
        ShowWarningThresholdLine = ShowWarningThresholdLine,
        IsEnabled = IsEnabled,
        IsCharted = IsCharted
    };
}
