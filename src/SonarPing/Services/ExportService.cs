using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using SonarPing.Data;
using SonarPing.Models;

namespace SonarPing.Services;

public sealed class ExportService
{
    private const string ExportDateTimeFormat = "yyyy-MM-dd HH:mm:ss";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    private readonly SampleRepository _samples;

    public ExportService(SampleRepository samples)
    {
        _samples = samples;
    }

    public async Task ExportAsync(
        string path,
        DateTimeOffset fromUtc,
        DateTimeOffset toUtc,
        bool useLocalTime = false,
        CancellationToken cancellationToken = default)
    {
        var samples = _samples.GetInRange(fromUtc, toUtc);
        var ext = Path.GetExtension(path).ToLowerInvariant();

        if (ext == ".json")
        {
            var payload = new ExportDocument
            {
                TimeZone = useLocalTime ? TimeZoneInfo.Local.Id : "UTC",
                ExportedAt = FormatTimestamp(DateTimeOffset.UtcNow, useLocalTime),
                HostFilter = null,
                Range = new ExportRange
                {
                    Start = FormatTimestamp(fromUtc, useLocalTime),
                    End = FormatTimestamp(toUtc, useLocalTime)
                },
                Samples = samples.Select(s => ExportSampleDto.From(s, useLocalTime)).ToList()
            };

            await using var stream = File.Create(path);
            await JsonSerializer.SerializeAsync(stream, payload, JsonOptions, cancellationToken)
                .ConfigureAwait(false);
            return;
        }

        await File.WriteAllTextAsync(path, BuildSamplesCsv(samples, useLocalTime), Encoding.UTF8, cancellationToken)
            .ConfigureAwait(false);
    }

    private static string FormatTimestamp(DateTimeOffset utc, bool useLocalTime) =>
        (useLocalTime ? utc.ToLocalTime() : utc.ToUniversalTime())
            .ToString(ExportDateTimeFormat, CultureInfo.InvariantCulture);

    private static string BuildSamplesCsv(IReadOnlyList<PingSample> samples, bool useLocalTime)
    {
        var sb = new StringBuilder();
        var tsCol = useLocalTime ? "timestampLocal" : "timestampUtc";
        sb.AppendLine($"{tsCol},host,success,rttMs,statusText");
        foreach (var sample in samples)
        {
            sb.Append(Csv(FormatTimestamp(sample.TimestampUtc, useLocalTime))).Append(',');
            sb.Append(Csv(sample.Host)).Append(',');
            sb.Append(sample.Success ? "true" : "false").Append(',');
            sb.Append(sample.RttMs?.ToString(CultureInfo.InvariantCulture) ?? "").Append(',');
            sb.AppendLine(Csv(sample.StatusText));
        }

        return sb.ToString();
    }

    private static string Csv(string value)
    {
        if (value.Contains('"') || value.Contains(',') || value.Contains('\n') || value.Contains('\r'))
        {
            return $"\"{value.Replace("\"", "\"\"")}\"";
        }

        return value;
    }

    private sealed class ExportDocument
    {
        public string TimeZone { get; set; } = "UTC";
        public string ExportedAt { get; set; } = "";
        public string? HostFilter { get; set; }
        public ExportRange Range { get; set; } = new();
        public List<ExportSampleDto> Samples { get; set; } = new();
    }

    private sealed class ExportRange
    {
        public string Start { get; set; } = "";
        public string End { get; set; } = "";
    }

    private sealed class ExportSampleDto
    {
        public string Timestamp { get; set; } = "";
        public string Host { get; set; } = "";
        public bool Success { get; set; }
        public long? RttMs { get; set; }
        public string StatusText { get; set; } = "";

        public static ExportSampleDto From(PingSample sample, bool useLocalTime) => new()
        {
            Timestamp = FormatTimestamp(sample.TimestampUtc, useLocalTime),
            Host = sample.Host,
            Success = sample.Success,
            RttMs = sample.RttMs,
            StatusText = sample.StatusText
        };
    }
}
