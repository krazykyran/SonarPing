namespace SonarPing.Models;

public sealed class PingSample
{
    public long Id { get; set; }
    public DateTimeOffset TimestampUtc { get; set; }
    public string HostId { get; set; } = string.Empty;
    public string Host { get; set; } = string.Empty;
    public ProbeType ProbeType { get; set; } = ProbeType.Icmp;
    public string? ResolvedIp { get; set; }
    public bool Success { get; set; }
    public long? RttMs { get; set; }
    public string StatusText { get; set; } = string.Empty;
}
