using SonarPing.Models;

namespace SonarPing.Services;

/// <summary>
/// Per-host stateful detector emitting signal-only diagnostic events
/// (Connected, Outage, Recovery, HighLatency). Routine healthy replies emit nothing.
/// </summary>
public sealed class EventDetector
{
    private readonly object _gate = new();
    private bool _hasConnected;
    private bool _inOutage;

    public int WarningThresholdMs { get; private set; } = 200;

    public void Reset()
    {
        lock (_gate)
        {
            _hasConnected = false;
            _inOutage = false;
        }
    }

    public void Configure(int warningThresholdMs)
    {
        lock (_gate)
        {
            WarningThresholdMs = Math.Max(1, warningThresholdMs);
        }
    }

    public IReadOnlyList<DiagnosticEntry> Evaluate(PingSample sample, string displayName)
    {
        lock (_gate)
        {
            var hostLabel = string.IsNullOrWhiteSpace(displayName) ? sample.Host : displayName;

            if (!sample.Success)
            {
                if (_inOutage)
                {
                    return Array.Empty<DiagnosticEntry>();
                }

                _inOutage = true;
                return new[]
                {
                    new DiagnosticEntry
                    {
                        Timestamp = sample.TimestampUtc,
                        Severity = DiagnosticSeverity.Error,
                        Kind = DiagnosticKind.Outage,
                        HostId = sample.HostId,
                        Hostname = hostLabel,
                        Message = $"Outage detected: {sample.StatusText}",
                        SampleId = sample.Id
                    }
                };
            }

            var events = new List<DiagnosticEntry>(2);
            var rttText = sample.RttMs is long rtt ? $"{rtt} ms" : "ok";

            if (_inOutage)
            {
                _inOutage = false;
                _hasConnected = true;
                events.Add(new DiagnosticEntry
                {
                    Timestamp = sample.TimestampUtc,
                    Severity = DiagnosticSeverity.Info,
                    Kind = DiagnosticKind.Recovery,
                    HostId = sample.HostId,
                    Hostname = hostLabel,
                    Message = $"Host restored ({rttText})",
                    SampleId = sample.Id
                });
            }
            else if (!_hasConnected)
            {
                _hasConnected = true;
                events.Add(new DiagnosticEntry
                {
                    Timestamp = sample.TimestampUtc,
                    Severity = DiagnosticSeverity.Info,
                    Kind = DiagnosticKind.Connected,
                    HostId = sample.HostId,
                    Hostname = hostLabel,
                    Message = $"Host connected ({rttText})",
                    SampleId = sample.Id
                });
            }

            if (sample.RttMs is long rttMs && rttMs > WarningThresholdMs)
            {
                events.Add(new DiagnosticEntry
                {
                    Timestamp = sample.TimestampUtc,
                    Severity = DiagnosticSeverity.Warning,
                    Kind = DiagnosticKind.HighLatency,
                    HostId = sample.HostId,
                    Hostname = hostLabel,
                    Message = $"High latency {rttMs} ms (threshold {WarningThresholdMs} ms)",
                    SampleId = sample.Id
                });
            }

            return events;
        }
    }
}
