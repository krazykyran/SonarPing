using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.UI.Dispatching;
using SonarPing.Data;
using SonarPing.Models;
using SonarPing.Services;

namespace SonarPing.ViewModels;

public partial class MainViewModel : ObservableObject, IAsyncDisposable
{
    private readonly SettingsRepository _settingsRepo;
    private readonly SampleRepository _samples;
    private readonly PingService _pingService;
    private readonly DispatcherQueue _dispatcher;

    [ObservableProperty]
    private string _host = "8.8.8.8";

    [ObservableProperty]
    private bool _isRunning;

    [ObservableProperty]
    private string _statusText = "Stopped";

    public DiagnosticsViewModel Diagnostics { get; }

    /// <summary>Extract-ready sink — apps can log without touching the pane VM.</summary>
    public IDiagnosticsSink DiagnosticsSink => Diagnostics;

    public ChartViewModel Chart { get; }

    public MainViewModel(
        SettingsRepository settingsRepo,
        SampleRepository samples,
        PingService pingService,
        ChartViewModel chart,
        DispatcherQueue dispatcher)
    {
        _settingsRepo = settingsRepo;
        _samples = samples;
        _pingService = pingService;
        Chart = chart;
        _dispatcher = dispatcher;
        Diagnostics = new DiagnosticsViewModel();

        var settings = _settingsRepo.Load();
        Host = settings.Host;
        _pingService.ApplySettings(settings);

        foreach (var sample in _samples.GetRecent(100))
        {
            Diagnostics.AddEntry(FromSample(sample));
        }

        Chart.FollowLiveEdge();

        _pingService.SampleRecorded += OnSampleRecorded;
        _pingService.EventRecorded += OnEventRecorded;

        // Start immediately; user stops only when changing host (or pausing).
        StartMonitoring();
    }

    private void OnSampleRecorded(object? sender, PingSample sample)
    {
        _dispatcher.TryEnqueue(() =>
        {
            DiagnosticsSink.Add(
                sample.Success ? DiagnosticSeverity.Info : DiagnosticSeverity.Error,
                sample.StatusText,
                sample.TimestampUtc);
            Chart.OnSample(sample);

            var lossLeft = _pingService.SimulatedLossRemaining;
            var latencyLeft = _pingService.SimulatedLatencyRemaining;
            if (lossLeft > 0)
            {
                StatusText = $"Simulating loss — {lossLeft} ping(s) left";
            }
            else if (latencyLeft > 0)
            {
                StatusText = $"Simulating latency 2× — {latencyLeft} ping(s) left";
            }
            else if (sample.StatusText.Contains("(simulated", StringComparison.Ordinal)
                     && IsRunning)
            {
                var settings = _settingsRepo.Load();
                StatusText = $"Pinging {Host} every {settings.IntervalSeconds}s";
            }
        });
    }

    private void OnEventRecorded(object? sender, PingEvent evt)
    {
        if (evt.Severity != EventSeverity.Warning)
        {
            return;
        }

        _dispatcher.TryEnqueue(() =>
        {
            DiagnosticsSink.Add(
                DiagnosticSeverity.Warning,
                evt.Message,
                evt.TimestampUtc);
        });
    }

    public void JumpToDiagnostic(DiagnosticEntry entry)
    {
        if (entry.Severity is not (DiagnosticSeverity.Error or DiagnosticSeverity.Warning))
        {
            return;
        }

        Chart.CenterOn(entry.Timestamp.ToUniversalTime());
    }

    [RelayCommand]
    private async Task ToggleAsync()
    {
        if (IsRunning)
        {
            await _pingService.StopAsync();
            IsRunning = false;
            StatusText = "Stopped";
            return;
        }

        StartMonitoring();
    }

    private void StartMonitoring()
    {
        var settings = _settingsRepo.Load();
        settings.Host = string.IsNullOrWhiteSpace(Host) ? "8.8.8.8" : Host.Trim();
        Host = settings.Host;
        _settingsRepo.Save(settings);
        _pingService.ApplySettings(settings);
        _pingService.Start();
        IsRunning = true;
        StatusText = $"Pinging {Host} every {settings.IntervalSeconds}s";
        Chart.FollowLiveEdge();
    }

    [RelayCommand]
    private void SaveHost()
    {
        var settings = _settingsRepo.Load();
        settings.Host = string.IsNullOrWhiteSpace(Host) ? "8.8.8.8" : Host.Trim();
        Host = settings.Host;
        _settingsRepo.Save(settings);
        _pingService.ApplySettings(settings);
    }

    [RelayCommand]
    private void SimulatePingLoss()
    {
        _pingService.QueueSimulatedLoss(5);
        StatusText = $"Next {_pingService.SimulatedLossRemaining} pings will record as loss";
    }

    [RelayCommand]
    private void SimulateHighLatency()
    {
        _pingService.QueueSimulatedLatency(5);
        StatusText = $"Next {_pingService.SimulatedLatencyRemaining} pings will record at 2× RTT";
    }

    private static DiagnosticEntry FromSample(PingSample sample) => new()
    {
        Timestamp = sample.TimestampUtc,
        Severity = sample.Success ? DiagnosticSeverity.Info : DiagnosticSeverity.Error,
        Message = sample.StatusText
    };

    public async ValueTask DisposeAsync()
    {
        _pingService.SampleRecorded -= OnSampleRecorded;
        _pingService.EventRecorded -= OnEventRecorded;
        await _pingService.DisposeAsync();
    }
}
