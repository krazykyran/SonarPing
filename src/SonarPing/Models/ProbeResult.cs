namespace SonarPing.Models;

public sealed class ProbeResult
{
    public DateTimeOffset TimestampUtc { get; init; } = DateTimeOffset.UtcNow;
    public bool Success { get; init; }
    public long? RttMs { get; init; }
    public string? ResolvedIp { get; init; }
    public string StatusText { get; init; } = string.Empty;
}
