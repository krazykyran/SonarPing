using SonarPing.Models;

namespace SonarPing.Services;

public sealed class EventDetector
{
    private readonly object _gate = new();
    private bool _inOutage;

    public int WarningThresholdMs { get; private set; } = 200;

    public void Reset()
    {
        lock (_gate)
        {
            _inOutage = false;
        }
    }

    public void Configure(AppSettings settings)
    {
        lock (_gate)
        {
            WarningThresholdMs = Math.Max(1, settings.WarningThresholdMs);
        }
    }

    /// <summary>
    /// Evaluates a sample and returns at most one event
    /// (outage start, recovery, or high-latency warning).
    /// </summary>
    public PingEvent? Evaluate(PingSample sample)
    {
        lock (_gate)
        {
            if (!sample.Success)
            {
                if (_inOutage)
                {
                    return null;
                }

                _inOutage = true;
                return new PingEvent
                {
                    TimestampUtc = sample.TimestampUtc,
                    Severity = EventSeverity.Critical,
                    Kind = EventKind.Outage,
                    Message = $"Outage detected for {sample.Host}: {sample.StatusText}",
                    SampleId = sample.Id
                };
            }

            if (_inOutage)
            {
                _inOutage = false;
                var rttText = sample.RttMs is long rtt ? $"{rtt}ms" : "ok";
                return new PingEvent
                {
                    TimestampUtc = sample.TimestampUtc,
                    Severity = EventSeverity.Info,
                    Kind = EventKind.Recovery,
                    Message = $"Restored for {sample.Host}: {rttText}",
                    SampleId = sample.Id
                };
            }

            if (sample.RttMs is not long rttMs)
            {
                return null;
            }

            return MaybeWarning(sample, rttMs);
        }
    }

    private PingEvent? MaybeWarning(PingSample sample, long rtt)
    {
        if (rtt <= WarningThresholdMs)
        {
            return null;
        }

        return new PingEvent
        {
            TimestampUtc = sample.TimestampUtc,
            Severity = EventSeverity.Warning,
            Kind = EventKind.HighLatency,
            Message = $"High latency {rtt}ms (threshold {WarningThresholdMs}ms)",
            SampleId = sample.Id
        };
    }
}
