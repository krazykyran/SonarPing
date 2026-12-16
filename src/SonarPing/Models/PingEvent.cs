namespace SonarPing.Models;

public enum EventSeverity
{
    Info,
    Warning,
    Critical
}

public enum EventKind
{
    HighLatency,
    Outage,
    Recovery
}

public sealed class PingEvent
{
    public long Id { get; set; }
    public DateTimeOffset TimestampUtc { get; set; }
    public EventSeverity Severity { get; set; }
    public EventKind Kind { get; set; }
    public string Message { get; set; } = string.Empty;
    public long? SampleId { get; set; }
}
