using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using SonarPing.Data;
using SonarPing.Models;

namespace SonarPing.Services;

public sealed class ExportService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    private readonly SampleRepository _samples;
    private readonly EventRepository _events;

    public ExportService(SampleRepository samples, EventRepository events)
    {
        _samples = samples;
        _events = events;
    }

    public async Task ExportAsync(
        string path,
        DateTimeOffset fromUtc,
        DateTimeOffset toUtc,
        CancellationToken cancellationToken = default)
    {
        var samples = _samples.GetInRange(fromUtc, toUtc);
        var events = _events.GetInRange(fromUtc, toUtc);
        var ext = Path.GetExtension(path).ToLowerInvariant();

        if (ext == ".json")
        {
            var payload = new ExportDocument
            {
                ExportedAtUtc = DateTimeOffset.UtcNow,
                HostFilter = null,
                Range = new ExportRange { StartUtc = fromUtc, EndUtc = toUtc },
                Samples = samples.Select(ExportSampleDto.From).ToList(),
                Events = events.Select(ExportEventDto.From).ToList()
            };

            await using var stream = File.Create(path);
            await JsonSerializer.SerializeAsync(stream, payload, JsonOptions, cancellationToken)
                .ConfigureAwait(false);
            return;
        }

        // CSV → paired files sharing the basename.
        var directory = Path.GetDirectoryName(path) ?? ".";
        var baseName = Path.GetFileNameWithoutExtension(path);
        if (baseName.EndsWith("-samples", StringComparison.OrdinalIgnoreCase)
            || baseName.EndsWith("-events", StringComparison.OrdinalIgnoreCase))
        {
            var cut = baseName.LastIndexOf('-');
            baseName = baseName[..cut];
        }

        var samplesPath = Path.Combine(directory, $"{baseName}-samples.csv");
        var eventsPath = Path.Combine(directory, $"{baseName}-events.csv");

        await File.WriteAllTextAsync(samplesPath, BuildSamplesCsv(samples), Encoding.UTF8, cancellationToken)
            .ConfigureAwait(false);
        await File.WriteAllTextAsync(eventsPath, BuildEventsCsv(events), Encoding.UTF8, cancellationToken)
            .ConfigureAwait(false);
    }

    private static string BuildSamplesCsv(IReadOnlyList<PingSample> samples)
    {
        var sb = new StringBuilder();
        sb.AppendLine("timestampUtc,host,success,rttMs,statusText");
        foreach (var sample in samples)
        {
            sb.Append(Csv(sample.TimestampUtc.UtcDateTime.ToString("o", CultureInfo.InvariantCulture))).Append(',');
            sb.Append(Csv(sample.Host)).Append(',');
            sb.Append(sample.Success ? "true" : "false").Append(',');
            sb.Append(sample.RttMs?.ToString(CultureInfo.InvariantCulture) ?? "").Append(',');
            sb.AppendLine(Csv(sample.StatusText));
        }

        return sb.ToString();
    }

    private static string BuildEventsCsv(IReadOnlyList<PingEvent> events)
    {
        var sb = new StringBuilder();
        sb.AppendLine("timestampUtc,severity,kind,message,sampleId");
        foreach (var evt in events)
        {
            sb.Append(Csv(evt.TimestampUtc.UtcDateTime.ToString("o", CultureInfo.InvariantCulture))).Append(',');
            sb.Append(Csv(evt.Severity.ToString())).Append(',');
            sb.Append(Csv(evt.Kind.ToString())).Append(',');
            sb.Append(Csv(evt.Message)).Append(',');
            sb.AppendLine(evt.SampleId?.ToString(CultureInfo.InvariantCulture) ?? "");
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
        public DateTimeOffset ExportedAtUtc { get; set; }
        public string? HostFilter { get; set; }
        public ExportRange Range { get; set; } = new();
        public List<ExportSampleDto> Samples { get; set; } = new();
        public List<ExportEventDto> Events { get; set; } = new();
    }

    private sealed class ExportRange
    {
        public DateTimeOffset StartUtc { get; set; }
        public DateTimeOffset EndUtc { get; set; }
    }

    private sealed class ExportSampleDto
    {
        public DateTimeOffset TimestampUtc { get; set; }
        public string Host { get; set; } = "";
        public bool Success { get; set; }
        public long? RttMs { get; set; }
        public string StatusText { get; set; } = "";

        public static ExportSampleDto From(PingSample sample) => new()
        {
            TimestampUtc = sample.TimestampUtc,
            Host = sample.Host,
            Success = sample.Success,
            RttMs = sample.RttMs,
            StatusText = sample.StatusText
        };
    }

    private sealed class ExportEventDto
    {
        public DateTimeOffset TimestampUtc { get; set; }
        public string Severity { get; set; } = "";
        public string Kind { get; set; } = "";
        public string Message { get; set; } = "";
        public long? SampleId { get; set; }

        public static ExportEventDto From(PingEvent evt) => new()
        {
            TimestampUtc = evt.TimestampUtc,
            Severity = evt.Severity.ToString(),
            Kind = evt.Kind.ToString(),
            Message = evt.Message,
            SampleId = evt.SampleId
        };
    }
}
