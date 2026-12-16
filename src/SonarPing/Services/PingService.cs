using System.Net.NetworkInformation;
using SonarPing.Data;
using SonarPing.Models;

namespace SonarPing.Services;

public sealed class PingService : IAsyncDisposable
{
    private readonly SampleRepository _samples;
    private readonly EventRepository _events;
    private readonly EventDetector _detector;
    private readonly object _gate = new();

    private CancellationTokenSource? _cts;
    private Task? _loop;
    private AppSettings _settings = new();
    private int _simulatedLossRemaining;
    private int _simulatedLatencyRemaining;

    public event EventHandler<PingSample>? SampleRecorded;
    public event EventHandler<PingEvent>? EventRecorded;

    public bool IsRunning { get; private set; }

    /// <summary>How many upcoming pings will be logged as timeouts (ICMP still sent).</summary>
    public int SimulatedLossRemaining
    {
        get
        {
            lock (_gate)
            {
                return _simulatedLossRemaining;
            }
        }
    }

    /// <summary>How many upcoming successful pings will be logged at 2× actual RTT.</summary>
    public int SimulatedLatencyRemaining
    {
        get
        {
            lock (_gate)
            {
                return _simulatedLatencyRemaining;
            }
        }
    }

    /// <summary>Add <paramref name="count"/> more pings that send ICMP but record as timed out.</summary>
    public void QueueSimulatedLoss(int count = 5)
    {
        lock (_gate)
        {
            _simulatedLossRemaining = Math.Max(0, _simulatedLossRemaining + count);
        }
    }

    /// <summary>Add <paramref name="count"/> more pings that send ICMP but record RTT as 2×.</summary>
    public void QueueSimulatedLatency(int count = 5)
    {
        lock (_gate)
        {
            _simulatedLatencyRemaining = Math.Max(0, _simulatedLatencyRemaining + count);
        }
    }

    public PingService(SampleRepository samples, EventRepository events, EventDetector detector)
    {
        _samples = samples;
        _events = events;
        _detector = detector;
    }

    public void ApplySettings(AppSettings settings)
    {
        lock (_gate)
        {
            _settings = new AppSettings
            {
                Host = settings.Host,
                IntervalSeconds = settings.IntervalSeconds,
                TimeoutMs = settings.TimeoutMs,
                WarningMultiplier = settings.WarningMultiplier,
                RollingWindow = settings.RollingWindow
            };
            _detector.Configure(_settings);
        }
    }

    public void Start()
    {
        if (IsRunning)
        {
            return;
        }

        _cts = new CancellationTokenSource();
        IsRunning = true;
        _loop = Task.Run(() => RunAsync(_cts.Token));
    }

    public async Task StopAsync()
    {
        if (!IsRunning || _cts is null)
        {
            return;
        }

        _cts.Cancel();
        if (_loop is not null)
        {
            try
            {
                await _loop.ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
            }
        }

        _cts.Dispose();
        _cts = null;
        _loop = null;
        IsRunning = false;
    }

    private async Task RunAsync(CancellationToken cancellationToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(Math.Max(1, _settings.IntervalSeconds)));

        // Immediate first ping
        await PingOnceAsync(cancellationToken).ConfigureAwait(false);

        while (await timer.WaitForNextTickAsync(cancellationToken).ConfigureAwait(false))
        {
            // Refresh interval if settings changed mid-run (recreate timer by breaking and restarting is heavy;
            // interval is fixed for stage 0 at 5s via settings; still re-read host/timeout each tick).
            await PingOnceAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task PingOnceAsync(CancellationToken cancellationToken)
    {
        AppSettings settings;
        var simulateLoss = false;
        var simulateLatency = false;
        lock (_gate)
        {
            settings = _settings;
            // Loss wins when both are queued; latency is consumed on a later successful tick.
            if (_simulatedLossRemaining > 0)
            {
                _simulatedLossRemaining--;
                simulateLoss = true;
            }
            else if (_simulatedLatencyRemaining > 0)
            {
                _simulatedLatencyRemaining--;
                simulateLatency = true;
            }
        }

        var sample = new PingSample
        {
            TimestampUtc = DateTimeOffset.UtcNow,
            Host = settings.Host
        };

        string? replyAddress = null;
        try
        {
            using var ping = new Ping();
            var reply = await ping.SendPingAsync(settings.Host, settings.TimeoutMs)
                .WaitAsync(cancellationToken)
                .ConfigureAwait(false);

            if (reply.Status == IPStatus.Success)
            {
                sample.Success = true;
                sample.RttMs = reply.RoundtripTime;
                replyAddress = reply.Address?.ToString() ?? settings.Host;
                sample.StatusText = $"Reply from {replyAddress}: time={reply.RoundtripTime}ms";
            }
            else
            {
                sample.Success = false;
                sample.StatusText = reply.Status == IPStatus.TimedOut
                    ? "Request timed out."
                    : $"Ping failed: {reply.Status}";
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            sample.Success = false;
            sample.StatusText = $"Ping failed: {ex.Message}";
        }

        // Still sent ICMP above; substitute the recorded outcome for UI/DB/chart.
        if (simulateLoss)
        {
            sample.Success = false;
            sample.RttMs = null;
            sample.StatusText = "Request timed out. (simulated)";
        }
        else if (simulateLatency && sample.Success && sample.RttMs is long actualRtt)
        {
            var doubled = actualRtt * 2;
            sample.RttMs = doubled;
            sample.StatusText =
                $"Reply from {replyAddress ?? settings.Host}: time={doubled}ms (simulated 2x)";
        }

        try
        {
            _samples.Insert(sample);
            SampleRecorded?.Invoke(this, sample);

            var evt = _detector.Evaluate(sample);
            if (evt is not null)
            {
                evt.SampleId = sample.Id;
                _events.Insert(evt);
                EventRecorded?.Invoke(this, evt);
            }
        }
        catch (Exception ex)
        {
            // Keep the ping loop alive; surface persistence failures as a failed sample line.
            sample.Success = false;
            sample.StatusText = $"Persist failed: {ex.Message}";
            try
            {
                SampleRecorded?.Invoke(this, sample);
            }
            catch
            {
                // Ignore secondary UI notification failures.
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        await StopAsync().ConfigureAwait(false);
    }
}
