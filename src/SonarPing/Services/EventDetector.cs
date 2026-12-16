using SonarPing.Models;

namespace SonarPing.Services;

public sealed class EventDetector
{
    private readonly object _gate = new();
    private readonly Queue<long> _recentSuccessfulRtts = new();
    private bool _inOutage;

    public int RollingWindow { get; private set; } = 20;
    public double WarningMultiplier { get; private set; } = 2.0;
    public int MinSamplesForWarning { get; set; } = 5;

    public void Reset()
    {
        lock (_gate)
        {
            _recentSuccessfulRtts.Clear();
            _inOutage = false;
        }
    }

    public void Configure(AppSettings settings)
    {
        lock (_gate)
        {
            RollingWindow = settings.RollingWindow;
            WarningMultiplier = settings.WarningMultiplier;
        }
    }

    /// <summary>
    /// Evaluates a sample and returns at most one event (outage start or high-latency warning).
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

            _inOutage = false;

            if (sample.RttMs is not long rtt)
            {
                return null;
            }

            var warning = MaybeWarning(sample, rtt);

            _recentSuccessfulRtts.Enqueue(rtt);
            while (_recentSuccessfulRtts.Count > RollingWindow)
            {
                _recentSuccessfulRtts.Dequeue();
            }

            return warning;
        }
    }

    private PingEvent? MaybeWarning(PingSample sample, long rtt)
    {
        if (_recentSuccessfulRtts.Count < MinSamplesForWarning)
        {
            return null;
        }

        var mean = _recentSuccessfulRtts.Average();
        var threshold = mean * WarningMultiplier;
        if (rtt <= threshold)
        {
            return null;
        }

        return new PingEvent
        {
            TimestampUtc = sample.TimestampUtc,
            Severity = EventSeverity.Warning,
            Kind = EventKind.HighLatency,
            Message = $"High latency {rtt}ms (avg {mean:F0}ms, threshold {threshold:F0}ms)",
            SampleId = sample.Id
        };
    }
}
