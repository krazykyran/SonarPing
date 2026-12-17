using System.Collections.Concurrent;
using System.Diagnostics;
using SonarPing.Data;
using SonarPing.Models;
using SonarPing.Services.Probes;

namespace SonarPing.Services;

/// <summary>
/// Runs an independent PeriodicTimer + EventDetector loop per enabled host
/// so timeouts on one host never stall or skew probing of sibling hosts.
/// </summary>
public sealed class MonitorCoordinator : IAsyncDisposable
{
    private readonly SampleRepository _samples;
    private readonly DiagnosticsRepository _diagnostics;
    private readonly ProbeFactory _probes;
    private readonly ConcurrentDictionary<Guid, HostRunner> _runners = new();
    private readonly object _stateGate = new();
    private bool _isMonitoringAll;
    private bool _disposed;

    public bool IsMonitoring => _isMonitoringAll;

    public event EventHandler<PingSample>? SampleRecorded;
    public event EventHandler<DiagnosticEntry>? DiagnosticRecorded;

    public MonitorCoordinator(
        SampleRepository samples,
        DiagnosticsRepository diagnostics,
        ProbeFactory probes)
    {
        _samples = samples;
        _diagnostics = diagnostics;
        _probes = probes;
    }

    public void StartAll(IEnumerable<HostConfig> hosts)
    {
        lock (_stateGate)
        {
            if (_disposed)
            {
                return;
            }

            _isMonitoringAll = true;
            foreach (var host in hosts)
            {
                if (host.IsEnabled)
                {
                    StartOrUpdateRunnerUnlocked(host);
                }
            }
        }
    }

    public async Task StopAllAsync()
    {
        List<HostRunner> toStop;
        lock (_stateGate)
        {
            _isMonitoringAll = false;
            toStop = _runners.Values.ToList();
            _runners.Clear();
        }

        await Task.WhenAll(toStop.Select(r => r.StopAsync())).ConfigureAwait(false);
    }

    public async Task SyncHostAsync(HostConfig host)
    {
        HostRunner? stopRunner = null;
        lock (_stateGate)
        {
            if (_disposed)
            {
                return;
            }

            if (!_isMonitoringAll || !host.IsEnabled)
            {
                _runners.TryRemove(host.Id, out stopRunner);
            }
            else
            {
                StartOrUpdateRunnerUnlocked(host);
            }
        }

        if (stopRunner is not null)
        {
            await stopRunner.StopAsync().ConfigureAwait(false);
        }
    }

    public async Task RemoveHostAsync(Guid hostId)
    {
        if (_runners.TryRemove(hostId, out var runner))
        {
            await runner.StopAsync().ConfigureAwait(false);
        }
    }

    public int QueueSimulatedLoss(Guid hostId, int count = 5)
    {
        if (_runners.TryGetValue(hostId, out var runner))
        {
            return runner.QueueSimulatedLoss(count);
        }

        return 0;
    }

    public int QueueSimulatedLatency(Guid hostId, int count = 5)
    {
        if (_runners.TryGetValue(hostId, out var runner))
        {
            return runner.QueueSimulatedLatency(count);
        }

        return 0;
    }

    public (int LossRemaining, int LatencyRemaining) GetSimulationCounts(Guid hostId)
    {
        return _runners.TryGetValue(hostId, out var runner)
            ? (runner.SimulatedLossRemaining, runner.SimulatedLatencyRemaining)
            : (0, 0);
    }

    private void StartOrUpdateRunnerUnlocked(HostConfig host)
    {
        if (_runners.TryGetValue(host.Id, out var existing))
        {
            existing.UpdateConfig(host);
            return;
        }

        var runner = new HostRunner(host, _probes, _samples, _diagnostics, OnSample, OnDiagnostic);
        if (_runners.TryAdd(host.Id, runner))
        {
            runner.Start();
        }
    }

    private void OnSample(PingSample sample) => SampleRecorded?.Invoke(this, sample);

    private void OnDiagnostic(DiagnosticEntry entry) => DiagnosticRecorded?.Invoke(this, entry);

    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        await StopAllAsync().ConfigureAwait(false);
    }

    private sealed class HostRunner
    {
        private readonly ProbeFactory _probes;
        private readonly SampleRepository _samples;
        private readonly DiagnosticsRepository _diagnostics;
        private readonly Action<PingSample> _onSample;
        private readonly Action<DiagnosticEntry> _onDiagnostic;
        private readonly EventDetector _detector = new();
        private readonly object _configGate = new();

        private HostConfig _config;
        private CancellationTokenSource? _cts;
        private Task? _loopTask;
        private int _simulatedLossRemaining;
        private int _simulatedLatencyRemaining;

        public int SimulatedLossRemaining => Volatile.Read(ref _simulatedLossRemaining);
        public int SimulatedLatencyRemaining => Volatile.Read(ref _simulatedLatencyRemaining);

        public HostRunner(
            HostConfig config,
            ProbeFactory probes,
            SampleRepository samples,
            DiagnosticsRepository diagnostics,
            Action<PingSample> onSample,
            Action<DiagnosticEntry> onDiagnostic)
        {
            _config = config.Clone();
            _probes = probes;
            _samples = samples;
            _diagnostics = diagnostics;
            _onSample = onSample;
            _onDiagnostic = onDiagnostic;
            _detector.Configure(_config.WarningThresholdMs);
        }

        public void UpdateConfig(HostConfig updated)
        {
            lock (_configGate)
            {
                var targetChanged =
                    !string.Equals(_config.Address, updated.Address, StringComparison.OrdinalIgnoreCase)
                    || _config.ProbeType != updated.ProbeType
                    || _config.Port != updated.Port;

                _config = updated.Clone();
                _detector.Configure(_config.WarningThresholdMs);
                if (targetChanged)
                {
                    _detector.Reset();
                }
            }
        }

        public int QueueSimulatedLoss(int count)
        {
            if (count <= 0)
            {
                return SimulatedLossRemaining;
            }

            return Interlocked.Add(ref _simulatedLossRemaining, count);
        }

        public int QueueSimulatedLatency(int count)
        {
            if (count <= 0)
            {
                return SimulatedLatencyRemaining;
            }

            return Interlocked.Add(ref _simulatedLatencyRemaining, count);
        }

        public void Start()
        {
            _detector.Reset();
            _cts = new CancellationTokenSource();
            _loopTask = Task.Run(() => RunLoopAsync(_cts.Token));
        }

        public async Task StopAsync()
        {
            var cts = _cts;
            var task = _loopTask;
            _cts = null;
            _loopTask = null;

            if (cts is not null)
            {
                try
                {
                    await cts.CancelAsync().ConfigureAwait(false);
                }
                catch
                {
                    // Ignore cancellation races.
                }
            }

            if (task is not null)
            {
                try
                {
                    await task.ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    // Expected on shutdown.
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"HostRunner stop error: {ex.Message}");
                }
            }

            cts?.Dispose();
        }

        private async Task RunLoopAsync(CancellationToken ct)
        {
            await ExecuteOnceAsync(ct).ConfigureAwait(false);

            while (!ct.IsCancellationRequested)
            {
                var intervalSec = GetSnapshot().IntervalSeconds;
                try
                {
                    await Task.Delay(TimeSpan.FromSeconds(Math.Max(1, intervalSec)), ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    break;
                }

                await ExecuteOnceAsync(ct).ConfigureAwait(false);
            }
        }

        private async Task ExecuteOnceAsync(CancellationToken ct)
        {
            var config = GetSnapshot();
            var probe = _probes.Get(config.ProbeType);

            ProbeResult result;
            try
            {
                result = await probe.ExecuteAsync(config, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                result = new ProbeResult
                {
                    TimestampUtc = DateTimeOffset.UtcNow,
                    Success = false,
                    StatusText = $"Probe error: {ex.Message}"
                };
            }

            if (ct.IsCancellationRequested)
            {
                return;
            }

            var sample = new PingSample
            {
                TimestampUtc = result.TimestampUtc,
                HostId = config.Id.ToString("D"),
                Host = config.EffectiveName,
                ProbeType = config.ProbeType,
                ResolvedIp = result.ResolvedIp,
                Success = result.Success,
                RttMs = result.RttMs,
                StatusText = result.StatusText
            };

            if (ConsumeCounter(ref _simulatedLossRemaining))
            {
                sample.Success = false;
                sample.RttMs = null;
                sample.StatusText = "Request timed out. (simulated)";
            }
            else if (ConsumeCounter(ref _simulatedLatencyRemaining) && sample.Success)
            {
                var baseRtt = Math.Max(1, sample.RttMs ?? 1);
                var doubled = Math.Max(baseRtt * 2, config.WarningThresholdMs + 25);
                sample.RttMs = doubled;
                sample.StatusText = $"{sample.StatusText} -> {doubled}ms (simulated latency)";
            }

            try
            {
                _samples.Insert(sample);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"Failed to persist sample: {ex.Message}");
            }

            _onSample(sample);

            var events = _detector.Evaluate(sample, config.EffectiveName);
            foreach (var evt in events)
            {
                try
                {
                    _diagnostics.Insert(evt);
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"Failed to persist diagnostic: {ex.Message}");
                }

                _onDiagnostic(evt);
            }
        }

        private HostConfig GetSnapshot()
        {
            lock (_configGate)
            {
                return _config.Clone();
            }
        }

        private static bool ConsumeCounter(ref int counter)
        {
            while (true)
            {
                var current = Volatile.Read(ref counter);
                if (current <= 0)
                {
                    return false;
                }

                if (Interlocked.CompareExchange(ref counter, current - 1, current) == current)
                {
                    return true;
                }
            }
        }
    }
}
