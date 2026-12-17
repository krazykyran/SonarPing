using System.Globalization;

namespace SonarPing.Models;

public sealed class ExportDocument
{
    public string TimeZone { get; set; } = "UTC";
    public string ExportedAt { get; set; } = string.Empty;
    public List<ExportHostDto> Hosts { get; set; } = new();
    public ExportRange Range { get; set; } = new();
    public List<ExportSampleDto> Samples { get; set; } = new();
}

public sealed class ExportHostDto
{
    public string Id { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;
    public string Address { get; set; } = string.Empty;
    public string ProbeType { get; set; } = string.Empty;
}

public sealed class ExportRange
{
    public string Start { get; set; } = string.Empty;
    public string End { get; set; } = string.Empty;
}

public sealed class ExportSampleDto
{
    public string Timestamp { get; set; } = string.Empty;
    public string Host { get; set; } = string.Empty;
    public string ProbeType { get; set; } = string.Empty;
    public string? ResolvedIp { get; set; }
    public bool Success { get; set; }
    public long? RttMs { get; set; }
    public string StatusText { get; set; } = string.Empty;

    public static ExportSampleDto From(PingSample sample, bool useLocalTime, string format) => new()
    {
        Timestamp = (useLocalTime ? sample.TimestampUtc.ToLocalTime() : sample.TimestampUtc.ToUniversalTime())
            .ToString(format, CultureInfo.InvariantCulture),
        Host = sample.Host,
        ProbeType = sample.ProbeType.ToString(),
        ResolvedIp = sample.ResolvedIp,
        Success = sample.Success,
        RttMs = sample.RttMs,
        StatusText = sample.StatusText
    };
}
