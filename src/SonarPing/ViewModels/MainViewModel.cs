using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using SonarPing.Data;
using SonarPing.Models;
using SonarPing.Services;
using Windows.Storage.Pickers;
using WinRT.Interop;

namespace SonarPing.ViewModels;

public partial class MainViewModel : ObservableObject, IAsyncDisposable
{
    private readonly SettingsRepository _settingsRepo;
    private readonly SampleRepository _samples;
    private readonly PingService _pingService;
    private readonly ExportService _export;
    private readonly NotificationService _notifications;
    private readonly TrayService _tray;
    private readonly DispatcherQueue _dispatcher;
    private Window? _window;
    private bool _disposed;

    [ObservableProperty]
    private string _host = "8.8.8.8";

    [ObservableProperty]
    private bool _isRunning;

    [ObservableProperty]
    private string _statusText = "Stopped";

    [ObservableProperty]
    private bool _minimizeToTray = true;

    [ObservableProperty]
    private bool _closeToTray = true;

    [ObservableProperty]
    private bool _notifyOnOutage = true;

    [ObservableProperty]
    private bool _notifyOnRecovery = true;

    [ObservableProperty]
    private bool _isExporting;

    public DiagnosticsViewModel Diagnostics { get; }

    /// <summary>Extract-ready sink — apps can log without touching the pane VM.</summary>
    public IDiagnosticsSink DiagnosticsSink => Diagnostics;

    public ChartViewModel Chart { get; }

    public MainViewModel(
        SettingsRepository settingsRepo,
        SampleRepository samples,
        PingService pingService,
        ChartViewModel chart,
        ExportService export,
        NotificationService notifications,
        TrayService tray,
        DispatcherQueue dispatcher)
    {
        _settingsRepo = settingsRepo;
        _samples = samples;
        _pingService = pingService;
        Chart = chart;
        _export = export;
        _notifications = notifications;
        _tray = tray;
        _dispatcher = dispatcher;
        Diagnostics = new DiagnosticsViewModel();

        var settings = _settingsRepo.Load();
        Host = settings.Host;
        MinimizeToTray = settings.MinimizeToTray;
        CloseToTray = settings.CloseToTray;
        NotifyOnOutage = settings.NotifyOnOutage;
        NotifyOnRecovery = settings.NotifyOnRecovery;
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

    public void AttachWindow(Window window)
    {
        _window = window;
        if (window is MainWindow mainWindow)
        {
            _tray.Attach(mainWindow, this);
            _tray.JumpToTimeRequested += OnTrayJumpToTime;
        }

        ExportViewportCommand.NotifyCanExecuteChanged();
    }

    private void OnTrayJumpToTime(object? sender, DateTimeOffset timestampUtc)
    {
        _dispatcher.TryEnqueue(() => Chart.CenterOn(timestampUtc));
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
        _dispatcher.TryEnqueue(() =>
        {
            var severity = evt.Severity switch
            {
                EventSeverity.Critical => DiagnosticSeverity.Error,
                EventSeverity.Warning => DiagnosticSeverity.Warning,
                _ => DiagnosticSeverity.Info
            };

            DiagnosticsSink.Add(severity, evt.Message, evt.TimestampUtc);

            if (!IsRunning)
            {
                return;
            }

            if (evt.Kind == EventKind.Outage)
            {
                _tray.RememberAlert(evt.TimestampUtc);
                _notifications.ShowOutage(evt);
            }
            else if (evt.Kind == EventKind.Recovery)
            {
                _tray.RememberAlert(evt.TimestampUtc);
                _notifications.ShowRecovery(evt);
            }
        });
    }

    public void JumpToDiagnostic(DiagnosticEntry entry)
    {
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

    partial void OnMinimizeToTrayChanged(bool value) => PersistUiSettings();
    partial void OnCloseToTrayChanged(bool value) => PersistUiSettings();
    partial void OnNotifyOnOutageChanged(bool value) => PersistUiSettings();
    partial void OnNotifyOnRecoveryChanged(bool value) => PersistUiSettings();

    private void PersistUiSettings()
    {
        if (_disposed)
        {
            return;
        }

        var settings = _settingsRepo.Load();
        settings.MinimizeToTray = MinimizeToTray;
        settings.CloseToTray = CloseToTray;
        settings.NotifyOnOutage = NotifyOnOutage;
        settings.NotifyOnRecovery = NotifyOnRecovery;
        _settingsRepo.Save(settings);
    }

    private bool CanExportViewport() => !IsExporting && _window is not null;

    [RelayCommand(CanExecute = nameof(CanExportViewport))]
    private async Task ExportViewportAsync()
    {
        if (_window is null || IsExporting)
        {
            return;
        }

        try
        {
            IsExporting = true;
            ExportViewportCommand.NotifyCanExecuteChanged();

            var useLocalTime = false;
            if (_window.Content?.XamlRoot is { } xamlRoot)
            {
                var tzDialog = new ContentDialog
                {
                    Title = "Export timestamps",
                    Content = "Choose the timezone for exported timestamps:",
                    PrimaryButtonText = "Local time",
                    SecondaryButtonText = "UTC",
                    CloseButtonText = "Cancel",
                    DefaultButton = ContentDialogButton.Primary,
                    XamlRoot = xamlRoot
                };

                var choice = await tzDialog.ShowAsync();
                if (choice == ContentDialogResult.None)
                {
                    return;
                }

                useLocalTime = choice == ContentDialogResult.Primary;
            }

            var picker = new FileSavePicker();
            var hwnd = WindowNative.GetWindowHandle(_window);
            InitializeWithWindow.Initialize(picker, hwnd);
            picker.SuggestedStartLocation = PickerLocationId.DocumentsLibrary;
            picker.SuggestedFileName = $"sonarping-{DateTime.Now:yyyyMMdd-HHmmss}";
            picker.FileTypeChoices.Add("JSON", [".json"]);
            picker.FileTypeChoices.Add("CSV", [".csv"]);

            var file = await picker.PickSaveFileAsync();
            if (file is null)
            {
                return;
            }

            await _export.ExportAsync(file.Path, Chart.ViewportStart, Chart.ViewportEnd, useLocalTime);
            var tzLabel = useLocalTime ? "local time" : "UTC";
            StatusText = $"Exported {file.Name} ({tzLabel})";
        }
        catch (Exception ex)
        {
            StatusText = $"Export failed: {ex.Message}";
            if (_window?.Content?.XamlRoot is { } root)
            {
                var dialog = new ContentDialog
                {
                    Title = "Export failed",
                    Content = ex.Message,
                    CloseButtonText = "OK",
                    XamlRoot = root
                };
                _ = dialog.ShowAsync();
            }
        }
        finally
        {
            IsExporting = false;
            ExportViewportCommand.NotifyCanExecuteChanged();
        }
    }

    private static DiagnosticEntry FromSample(PingSample sample) => new()
    {
        Timestamp = sample.TimestampUtc,
        Severity = sample.Success ? DiagnosticSeverity.Info : DiagnosticSeverity.Error,
        Message = sample.StatusText
    };

    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _pingService.SampleRecorded -= OnSampleRecorded;
        _pingService.EventRecorded -= OnEventRecorded;
        _tray.JumpToTimeRequested -= OnTrayJumpToTime;
        _tray.Dispose();
        _notifications.Dispose();
        await _pingService.DisposeAsync();
    }
}
