namespace SonarPing.Models;

public enum ProbeType
{
    Icmp,
    Tcp,
    Dns,
    Ntp,
    SnmpV2c,
    Http,
    Grpc
}

public static class ProbeTypeInfo
{
    public static string GetDisplayName(ProbeType type) => type switch
    {
        ProbeType.Icmp => "ICMP",
        ProbeType.Tcp => "TCP",
        ProbeType.Dns => "DNS",
        ProbeType.Ntp => "NTP",
        ProbeType.SnmpV2c => "SNMPv2c",
        ProbeType.Http => "HTTP/S",
        ProbeType.Grpc => "gRPC",
        _ => type.ToString()
    };

    /// <summary>Segoe Fluent Icons glyph for each probe type.</summary>
    public static string GetGlyph(ProbeType type) => type switch
    {
        ProbeType.Icmp => "\uE968",     // Signal / Ping
        ProbeType.Tcp => "\uE839",      // Ethernet / Port
        ProbeType.Dns => "\uE721",      // Search / Lookup
        ProbeType.Ntp => "\uE823",      // Clock
        ProbeType.SnmpV2c => "\uE9D9",  // Telemetry / Diagnostic
        ProbeType.Http => "\uE774",     // Globe / Web
        ProbeType.Grpc => "\uE958",     // Satellite / Streaming RPC
        _ => "\uE968"
    };

    public static int? GetDefaultPort(ProbeType type) => type switch
    {
        ProbeType.Tcp => 443,
        ProbeType.Dns => 53,
        ProbeType.Ntp => 123,
        ProbeType.SnmpV2c => 161,
        ProbeType.Grpc => 9200,         // Starlink Dishy default gRPC port
        _ => null
    };
}
