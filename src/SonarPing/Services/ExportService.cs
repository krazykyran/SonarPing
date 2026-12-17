using System.Globalization;
using System.Text;
using System.Text.Json;
using SonarPing.Data;
using SonarPing.Models;

namespace SonarPing.Services;

public sealed class ExportService
{
    private const string ExportDateTimeFormat = "yyyy-MM-dd HH:mm:ss";

    private readonly SampleRepository _samples;

    public ExportService(SampleRepository samples)
    {
        _samples = samples;
    }

    public async Task<int> ExportAsync(
        string path,
        IReadOnlyList<HostConfig> hosts,
        DateTimeOffset fromUtc,
        DateTimeOffset toUtc,
        bool useLocalTime = false,
        CancellationToken cancellationToken = default)
    {
        var hostIds = hosts.Select(h => h.Id.ToString("D")).ToList();
        var samples = _samples.GetInRangeForHosts(hostIds, fromUtc, toUtc);
        var ext = Path.GetExtension(path).ToLowerInvariant();

        if (ext == ".json")
        {
            var payload = new ExportDocument
            {
                TimeZone = useLocalTime ? TimeZoneInfo.Local.Id : "UTC",
                ExportedAt = FormatTimestamp(DateTimeOffset.UtcNow, useLocalTime),
                Hosts = hosts.Select(h => new ExportHostDto
                {
                    Id = h.Id.ToString("D"),
                    DisplayName = h.EffectiveName,
                    Address = h.Address,
                    ProbeType = h.ProbeType.ToString()
                }).ToList(),
                Range = new ExportRange
                {
                    Start = FormatTimestamp(fromUtc, useLocalTime),
                    End = FormatTimestamp(toUtc, useLocalTime)
                },
                Samples = samples.Select(s => ExportSampleDto.From(s, useLocalTime, ExportDateTimeFormat)).ToList()
            };

            await using var stream = File.Create(path);
            await JsonSerializer.SerializeAsync(
                stream,
                payload,
                AppJsonContext.Default.ExportDocument,
                cancellationToken).ConfigureAwait(false);
            return samples.Count;
        }

        await File.WriteAllTextAsync(
            path,
            BuildSamplesCsv(samples, useLocalTime),
            Encoding.UTF8,
            cancellationToken).ConfigureAwait(false);
        return samples.Count;
    }

    private static string FormatTimestamp(DateTimeOffset utc, bool useLocalTime) =>
        (useLocalTime ? utc.ToLocalTime() : utc.ToUniversalTime())
            .ToString(ExportDateTimeFormat, CultureInfo.InvariantCulture);

    private static string BuildSamplesCsv(IReadOnlyList<PingSample> samples, bool useLocalTime)
    {
        var sb = new StringBuilder();
        var tsCol = useLocalTime ? "timestampLocal" : "timestampUtc";
        sb.AppendLine($"{tsCol},host,probeType,resolvedIp,success,rttMs,statusText");
        foreach (var sample in samples)
        {
            sb.Append(Csv(FormatTimestamp(sample.TimestampUtc, useLocalTime))).Append(',');
            sb.Append(Csv(sample.Host)).Append(',');
            sb.Append(Csv(sample.ProbeType.ToString())).Append(',');
            sb.Append(Csv(sample.ResolvedIp ?? string.Empty)).Append(',');
            sb.Append(sample.Success ? "true" : "false").Append(',');
            sb.Append(sample.RttMs?.ToString(CultureInfo.InvariantCulture) ?? string.Empty).Append(',');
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
}
