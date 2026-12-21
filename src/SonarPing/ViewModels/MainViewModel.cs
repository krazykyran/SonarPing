using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using SkiaSharp;
using SonarPing.Data;
using SonarPing.Models;
using SonarPing.Services;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage.Pickers;
using Windows.Storage.Streams;
using Windows.UI;
using WinAppPickers = Microsoft.Windows.Storage.Pickers;
using WinRT.Interop;

namespace SonarPing.ViewModels;

public sealed partial class MainViewModel : ObservableObject, IAsyncDisposable
{
    private static readonly SolidColorBrush RunningGoodBrush = new(Color.FromArgb(255, 16, 124, 16));
    private static readonly SolidColorBrush RunningWarnBrush = new(Color.FromArgb(255, 224, 159, 36));
    private static readonly SolidColorBrush StoppedBrush = new(Color.FromArgb(255, 138, 138, 138));

    private readonly SqliteDb _db;
    private readonly SettingsService _settingsService;
    private readonly SampleRepository _samples;
    private readonly DiagnosticsRepository _diagnosticsRepo;
    private readonly MonitorCoordinator _coordinator;
    private readonly ExportService _export;
    private readonly NotificationService _notifications;
    private readonly TrayService _tray;
    private readonly DispatcherQueue _dispatcher;
    private readonly Dictionary<Guid, HostViewModel> _hostLookup = new();
    private readonly Dictionary<Guid, HostChartViewModel> _chartLookup = new();
    private readonly DispatcherQueueTimer _statusTimer;

    private Window? _window;
    private bool _disposed;
    private bool _suppressPersistence;

    public ObservableCollection<HostViewModel> Hosts { get; } = new();
    public ObservableCollection<HostViewModel> FilteredHosts { get; } = new();
    public ObservableCollection<HostChartViewModel> ChartCards { get; } = new();

    public ChartTimelineCoordinator Timeline { get; }
    public DiagnosticsViewModel Diagnostics { get; }
    public IDiagnosticsSink DiagnosticsSink => Diagnostics;

    public string DataFolderPath => _db.DataFolder;
    public string DatabaseFilePath => _db.DatabaseFilePath;
    public AppSettings CurrentSettings => _settingsService.Current;

    [ObservableProperty]
    public partial bool IsRunning { get; set; }

    [ObservableProperty]
    public partial string StatusText { get; set; }

    [ObservableProperty]
    public partial string HostSearchText { get; set; }

    [ObservableProperty]
    public partial HostViewModel? SelectedHost { get; set; }

    [ObservableProperty]
    public partial bool IsExporting { get; set; }

    // Workbench layout properties
    [ObservableProperty]
    public partial bool IsLeftPaneVisible { get; set; }

    [ObservableProperty]
    public partial double LeftPaneWidth { get; set; }

    [ObservableProperty]
    public partial bool IsDiagnosticsPaneVisible { get; set; }

    [ObservableProperty]
    public partial double DiagnosticsPaneHeight { get; set; }

    [ObservableProperty]
    public partial bool IsToolbarVisible { get; set; }

    [ObservableProperty]
    public partial bool IsStatusBarVisible { get; set; }

    [ObservableProperty]
    public partial double DefaultChartHeight { get; set; }

    [ObservableProperty]
    public partial string AppTheme { get; set; }

    // Status bar metrics
    [ObservableProperty]
    public partial string HostSummaryText { get; set; }

    [ObservableProperty]
    public partial string DbSizeText { get; set; }

    [ObservableProperty]
    public partial SolidColorBrush StatusDotBrush { get; set; }

    public string StartStopLabel => IsRunning ? "Stop All" : "Start All";
    public string StartStopGlyph => IsRunning ? "\uE71A" : "\uE768";
    public bool HasChartCards => ChartCards.Count > 0;
    public bool HasNoChartCards => ChartCards.Count == 0;
    public int HostCount => Hosts.Count;

    public bool CanExport => CanExportSelectedCharts();

    public bool CanReorderHosts => string.IsNullOrWhiteSpace(HostSearchText);

    public string ExportButtonLabel
    {
        get
        {
            var selected = ChartCards.Count(c => c.Host.IsSelectedForExport);
            return selected > 0 ? $"Export ({selected})" : "Export";
        }
    }

    public event EventHandler<string>? ThemeRequested;

    public MainViewModel(
        SqliteDb db,
        SettingsService settingsService,
        SampleRepository samples,
        DiagnosticsRepository diagnosticsRepo,
        MonitorCoordinator coordinator,
        ChartTimelineCoordinator timeline,
        ExportService export,
        NotificationService notifications,
        TrayService tray,
        DispatcherQueue dispatcher)
    {
        _db = db;
        _settingsService = settingsService;
        _samples = samples;
        _diagnosticsRepo = diagnosticsRepo;
        _coordinator = coordinator;
        Timeline = timeline;
        _export = export;
        _notifications = notifications;
        _tray = tray;
        _dispatcher = dispatcher;

        // Suppress settings persistence while initializing observable property defaults
        // before LoadSettingsIntoViewModel populates Hosts and layout from SQLite.
        _suppressPersistence = true;
        StatusText = "Stopped";
        HostSearchText = string.Empty;
        IsLeftPaneVisible = true;
        LeftPaneWidth = 280;
        IsDiagnosticsPaneVisible = true;
        DiagnosticsPaneHeight = 210;
        IsToolbarVisible = true;
        IsStatusBarVisible = true;
        DefaultChartHeight = 220;
        AppTheme = "System";
        HostSummaryText = "0 hosts";
        DbSizeText = "DB: 0 KB";
        StatusDotBrush = StoppedBrush;

        Diagnostics = new DiagnosticsViewModel(diagnosticsRepo);

        LoadSettingsIntoViewModel(_settingsService.Current);
        Diagnostics.LoadRecent(200);

        _coordinator.SampleRecorded += OnSampleRecorded;
        _coordinator.DiagnosticRecorded += OnDiagnosticRecorded;

        _statusTimer = _dispatcher.CreateTimer();
        _statusTimer.Interval = TimeSpan.FromSeconds(10);
        _statusTimer.Tick += (_, _) =>
        {
            RefreshStatusMetrics();
            if (IsRunning)
            {
                Timeline.AdvanceLiveIfFollowing();
            }
        };
        _statusTimer.Start();

        RefreshStatusMetrics();
        StartAllMonitoring();
    }

    public Window? OwnerWindow => _window;

    public void AttachWindow(Window window)
    {
        _window = window;
        if (window is MainWindow mainWindow)
        {
            _tray.Attach(mainWindow, this);
            _tray.JumpToTimeRequested += OnTrayJumpToTime;
        }

        ThemeRequested?.Invoke(this, AppTheme);
        NotifyExportCommandsChanged();
    }

    private void LoadSettingsIntoViewModel(AppSettings settings)
    {
        _suppressPersistence = true;
        try
        {
            AppTheme = settings.AppTheme;
            IsLeftPaneVisible = settings.IsLeftPaneVisible;
            LeftPaneWidth = settings.LeftPaneWidth;
            IsDiagnosticsPaneVisible = settings.IsDiagnosticsPaneVisible;
            DiagnosticsPaneHeight = settings.DiagnosticsPaneHeight;
            IsToolbarVisible = settings.IsToolbarVisible;
            IsStatusBarVisible = settings.IsStatusBarVisible;
            DefaultChartHeight = settings.DefaultChartHeight;

            RebuildHosts(settings.Hosts);
        }
        finally
        {
            _suppressPersistence = false;
        }
    }

    private void RebuildHosts(IEnumerable<HostConfig> configs)
    {
        foreach (var card in ChartCards)
        {
            card.Dispose();
        }

        ChartCards.Clear();
        _chartLookup.Clear();
        foreach (var h in Hosts)
        {
            h.ChartToggled -= OnHostChartToggled;
            h.PropertyChanged -= OnHostPropertyChanged;
        }

        Hosts.Clear();
        _hostLookup.Clear();

        var sinceUtc = DateTimeOffset.UtcNow - TimeSpan.FromMinutes(10);
        foreach (var cfg in configs)
        {
            AddHostInternal(cfg.Clone(), seedFromDb: true, sinceUtc);
        }

        SelectedHost = Hosts.FirstOrDefault();
        RefreshFilteredHosts();
        SyncChartCards();
        OnPropertyChanged(nameof(HostCount));
        RefreshStatusMetrics();
    }

    private HostViewModel AddHostInternal(HostConfig config, bool seedFromDb, DateTimeOffset? sinceUtc = null)
    {
        SettingsService.NormalizeHost(config, _settingsService.Current);
        var vm = new HostViewModel(config);
        vm.ChartToggled += OnHostChartToggled;
        vm.PropertyChanged += OnHostPropertyChanged;

        if (seedFromDb)
        {
            var recent = _samples.GetRecentForHost(vm.IdString, sinceUtc ?? DateTimeOffset.UtcNow - TimeSpan.FromMinutes(10));
            vm.SeedRecentSamples(recent);
        }

        Hosts.Add(vm);
        _hostLookup[vm.Id] = vm;
        return vm;
    }

    private void OnHostChartToggled(object? sender, HostViewModel host)
    {
        SyncChartCards();
        MarkDirtyAndSaveSettings();
    }

    private void OnHostPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(HostViewModel.IsSelectedForExport))
        {
            OnPropertyChanged(nameof(ExportButtonLabel));
        }
        else if (e.PropertyName is nameof(HostViewModel.HealthState) or nameof(HostViewModel.IsEnabled))
        {
            RefreshStatusMetrics();
        }
    }

    private void SyncChartCards()
    {
        var desiredIds = Hosts.Where(h => h.IsCharted).Select(h => h.Id).ToHashSet();

        // Remove unpinned charts
        for (var i = ChartCards.Count - 1; i >= 0; i--)
        {
            var card = ChartCards[i];
            if (!desiredIds.Contains(card.Host.Id))
            {
                card.Dispose();
                _chartLookup.Remove(card.Host.Id);
                ChartCards.RemoveAt(i);
            }
        }

        // Add or reorder charts to match Hosts order
        var targetIndex = 0;
        foreach (var host in Hosts)
        {
            if (!host.IsCharted)
            {
                continue;
            }

            if (!_chartLookup.TryGetValue(host.Id, out var card))
            {
                card = new HostChartViewModel(host, _samples, _diagnosticsRepo, Timeline, DefaultChartHeight);
                _chartLookup[host.Id] = card;
                ChartCards.Insert(targetIndex, card);
            }
            else
            {
                var currentIndex = ChartCards.IndexOf(card);
                if (currentIndex >= 0 && currentIndex != targetIndex)
                {
                    ChartCards.Move(currentIndex, targetIndex);
                }
            }

            targetIndex++;
        }

        OnPropertyChanged(nameof(HasChartCards));
        OnPropertyChanged(nameof(HasNoChartCards));
        OnPropertyChanged(nameof(ExportButtonLabel));
        NotifyExportCommandsChanged();
        RefreshStatusMetrics();
    }

    public void ApplyHostOrder(IReadOnlyList<HostViewModel> ordered)
    {
        if (!CanReorderHosts || ordered.Count != Hosts.Count)
        {
            return;
        }

        var changed = false;
        for (var targetIndex = 0; targetIndex < ordered.Count; targetIndex++)
        {
            var currentIndex = Hosts.IndexOf(ordered[targetIndex]);
            if (currentIndex < 0)
            {
                return;
            }

            if (currentIndex != targetIndex)
            {
                Hosts.Move(currentIndex, targetIndex);
                changed = true;
            }
        }

        if (changed)
        {
            SyncChartCards();
            MarkDirtyAndSaveSettings();
        }
    }

    private void RefreshFilteredHosts()
    {
        var query = HostSearchText.Trim();
        FilteredHosts.Clear();
        foreach (var host in Hosts)
        {
            if (string.IsNullOrEmpty(query)
                || host.DisplayName.Contains(query, StringComparison.OrdinalIgnoreCase)
                || host.Address.Contains(query, StringComparison.OrdinalIgnoreCase)
                || host.ResolvedIp.Contains(query, StringComparison.OrdinalIgnoreCase)
                || host.ProbeTag.Contains(query, StringComparison.OrdinalIgnoreCase))
            {
                FilteredHosts.Add(host);
            }
        }
    }

    private void OnSampleRecorded(object? sender, PingSample sample)
    {
        _dispatcher.TryEnqueue(() =>
        {
            if (_disposed || !Guid.TryParse(sample.HostId, out var hostGuid))
            {
                return;
            }

            if (_hostLookup.TryGetValue(hostGuid, out var hostVm))
            {
                hostVm.OnSample(sample);
            }

            if (_chartLookup.TryGetValue(hostGuid, out var chartVm))
            {
                chartVm.OnNewSample();
            }

            RefreshStatusMetrics();
        });
    }

    private void OnDiagnosticRecorded(object? sender, DiagnosticEntry entry)
    {
        _dispatcher.TryEnqueue(() =>
        {
            if (_disposed)
            {
                return;
            }

            Diagnostics.AddEntry(entry);

            if (!IsRunning)
            {
                return;
            }

            if (entry.Kind == DiagnosticKind.Outage)
            {
                _tray.RememberAlert(entry.Timestamp);
                _notifications.ShowOutage(entry);
            }
            else if (entry.Kind == DiagnosticKind.Recovery)
            {
                _tray.RememberAlert(entry.Timestamp);
                _notifications.ShowRecovery(entry);
            }
        });
    }

    private void OnTrayJumpToTime(object? sender, DateTimeOffset timestampUtc)
    {
        _dispatcher.TryEnqueue(() => Timeline.CenterOn(timestampUtc));
    }

    public void JumpToDiagnostic(DiagnosticEntry entry)
    {
        if (!string.IsNullOrWhiteSpace(entry.HostId)
            && Guid.TryParse(entry.HostId, out var hostId)
            && _hostLookup.TryGetValue(hostId, out var host))
        {
            SelectedHost = host;
            if (!host.IsCharted)
            {
                host.IsCharted = true;
            }
        }

        Timeline.CenterOn(entry.Timestamp.ToUniversalTime());
    }

    public async Task AddHostAsync(HostConfig config)
    {
        var vm = AddHostInternal(config, seedFromDb: false);
        SelectedHost = vm;
        RefreshFilteredHosts();
        SyncChartCards();
        OnPropertyChanged(nameof(HostCount));
        MarkDirtyAndSaveSettings();

        DiagnosticsSink.Add(
            DiagnosticSeverity.Info,
            vm.DisplayName,
            $"Host added ({vm.ProbeTag} · {vm.Address})",
            DiagnosticKind.System,
            vm.IdString);

        if (IsRunning && vm.IsEnabled)
        {
            await _coordinator.SyncHostAsync(vm.Config);
        }

        RefreshStatusMetrics();
    }

    public async Task UpdateHostAsync(HostViewModel hostVm, HostConfig updated)
    {
        updated.Id = hostVm.Id;
        SettingsService.NormalizeHost(updated, _settingsService.Current);
        hostVm.UpdateConfig(updated);
        RefreshFilteredHosts();
        SyncChartCards();
        MarkDirtyAndSaveSettings();

        if (_chartLookup.TryGetValue(hostVm.Id, out var chart))
        {
            chart.RefreshPlotSafe();
        }

        await _coordinator.SyncHostAsync(hostVm.Config);
        RefreshStatusMetrics();
    }

    public (int Samples, int Diagnostics) CountHostData(HostViewModel hostVm) =>
        (_samples.CountForHost(hostVm.IdString), _diagnosticsRepo.CountForHost(hostVm.IdString));

    public async Task RemoveHostAsync(HostViewModel hostVm)
    {
        await _coordinator.RemoveHostAsync(hostVm.Id);

        hostVm.ChartToggled -= OnHostChartToggled;
        hostVm.PropertyChanged -= OnHostPropertyChanged;
        Hosts.Remove(hostVm);
        _hostLookup.Remove(hostVm.Id);

        if (SelectedHost == hostVm)
        {
            SelectedHost = Hosts.FirstOrDefault();
        }

        RefreshFilteredHosts();
        SyncChartCards();
        OnPropertyChanged(nameof(HostCount));
        MarkDirtyAndSaveSettings();

        var samplesDeleted = _samples.DeleteForHost(hostVm.IdString);
        var diagnosticsDeleted = _diagnosticsRepo.DeleteForHost(hostVm.IdString);
        Diagnostics.RemoveForHost(hostVm.IdString);

        DiagnosticsSink.Add(
            DiagnosticSeverity.Info,
            "App",
            $"Host removed: {hostVm.DisplayName} ({samplesDeleted} samples, {diagnosticsDeleted} diagnostics purged)");

        RefreshStatusMetrics();
    }

    public async Task ToggleHostEnabledAsync(HostViewModel hostVm)
    {
        hostVm.IsEnabled = !hostVm.IsEnabled;
        MarkDirtyAndSaveSettings();
        await _coordinator.SyncHostAsync(hostVm.Config);

        DiagnosticsSink.Add(
            DiagnosticSeverity.Info,
            hostVm.DisplayName,
            hostVm.IsEnabled ? "Host monitoring resumed" : "Host monitoring paused",
            DiagnosticKind.System,
            hostVm.IdString);

        RefreshStatusMetrics();
    }

    public void UnpinChart(HostChartViewModel chart)
    {
        chart.Host.IsCharted = false;
    }

    public void ApplyAppSettings(AppSettings updated)
    {
        _settingsService.Save(updated);
        DefaultChartHeight = updated.DefaultChartHeight;
        foreach (var card in ChartCards)
        {
            card.ChartHeight = DefaultChartHeight;
        }

        StatusText = "Settings saved";
    }

    public void SetTheme(string theme)
    {
        if (theme is not ("System" or "Light" or "Dark"))
        {
            return;
        }

        AppTheme = theme;
        ThemeRequested?.Invoke(this, theme);
        PersistSettings();
    }

    public void ResetLayout()
    {
        IsLeftPaneVisible = true;
        LeftPaneWidth = 280;
        IsDiagnosticsPaneVisible = true;
        DiagnosticsPaneHeight = 210;
        IsToolbarVisible = true;
        IsStatusBarVisible = true;
        DefaultChartHeight = 220;
        foreach (var card in ChartCards)
        {
            card.ChartHeight = DefaultChartHeight;
        }

        PersistSettings();
        StatusText = "Layout reset to defaults";
    }

    public void RequestExit() => _tray.RequestExit();

    /// <summary>Used by single-instance activation when a second launch is attempted.</summary>
    public void BringToForeground() => _tray.ShowWindow();

    [RelayCommand]
    private async Task ToggleMonitoringAsync()
    {
        if (IsRunning)
        {
            await _coordinator.StopAllAsync();
            IsRunning = false;
            foreach (var h in Hosts)
            {
                h.SetIdle();
            }

            StatusText = "Stopped";
            DiagnosticsSink.Add(DiagnosticSeverity.Info, "App", "Monitoring stopped");
            RefreshStatusMetrics();
            return;
        }

        StartAllMonitoring();
    }

    private void StartAllMonitoring()
    {
        var enabled = Hosts.Where(h => h.IsEnabled).Select(h => h.Config).ToList();
        _coordinator.StartAll(enabled);
        IsRunning = true;
        Timeline.FollowLiveEdge();
        StatusText = enabled.Count == 0
            ? "Monitoring active (no enabled hosts)"
            : $"Monitoring {enabled.Count} host{(enabled.Count == 1 ? string.Empty : "s")}";
        DiagnosticsSink.Add(DiagnosticSeverity.Info, "App", $"Monitoring started ({enabled.Count} hosts)");
        RefreshStatusMetrics();
    }

    [RelayCommand]
    private void SelectAllCharts()
    {
        var allSelected = ChartCards.Count > 0 && ChartCards.All(c => c.Host.IsSelectedForExport);
        foreach (var card in ChartCards)
        {
            card.Host.IsSelectedForExport = !allSelected;
        }

        OnPropertyChanged(nameof(ExportButtonLabel));
    }

    [RelayCommand]
    private void SimulateLossOnSelected()
    {
        if (SelectedHost is null)
        {
            return;
        }

        SimulateLossOnHost(SelectedHost);
    }

    public void SimulateLossOnHost(HostViewModel host)
    {
        var remaining = _coordinator.QueueSimulatedLoss(host.Id, 5);
        StatusText = remaining > 0
            ? $"{host.DisplayName}: next {remaining} probe(s) simulated as loss"
            : $"Start monitoring to simulate loss on {host.DisplayName}";
    }

    [RelayCommand]
    private void SimulateLatencyOnSelected()
    {
        if (SelectedHost is null)
        {
            return;
        }

        SimulateLatencyOnHost(SelectedHost);
    }

    public void SimulateLatencyOnHost(HostViewModel host)
    {
        var remaining = _coordinator.QueueSimulatedLatency(host.Id, 5);
        StatusText = remaining > 0
            ? $"{host.DisplayName}: next {remaining} probe(s) simulated at high latency"
            : $"Start monitoring to simulate latency on {host.DisplayName}";
    }

    [RelayCommand]
    private void TestTrayNotification()
    {
        _notifications.ShowTest();
        StatusText = "Sent test tray notification";
        DiagnosticsSink.Add(DiagnosticSeverity.Info, "App", "Test tray notification sent");
    }

    [RelayCommand]
    private async Task ImportHostsAsync()
    {
        if (_window is null)
        {
            return;
        }

        try
        {
            var picker = new FileOpenPicker();
            InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(_window));
            picker.SettingsIdentifier = "SonarPing.HostsImport";
            picker.SuggestedStartLocation = PickerLocationId.DocumentsLibrary;
            picker.FileTypeFilter.Add(".json");

            var file = await picker.PickSingleFileAsync();
            if (file is null)
            {
                return;
            }

            var xamlRoot = (_window.Content as FrameworkElement)?.XamlRoot;
            if (xamlRoot is not null)
            {
                var confirm = new ContentDialog
                {
                    Title = "Import hosts",
                    Content =
                        "Replace the current host list with the hosts from this JSON file?\n\n" +
                        "Probe history in the local database is kept (matched by host id). App settings and layout are unchanged.",
                    PrimaryButtonText = "Replace Hosts",
                    CloseButtonText = "Cancel",
                    DefaultButton = ContentDialogButton.Close,
                    XamlRoot = xamlRoot
                };

                if (await confirm.ShowAsync() != ContentDialogResult.Primary)
                {
                    return;
                }
            }

            var document = await _settingsService.ImportHostsAsync(file.Path);
            var wasRunning = IsRunning;
            if (wasRunning)
            {
                await _coordinator.StopAllAsync();
                IsRunning = false;
            }

            RebuildHosts(document.Hosts);
            PersistSettings();

            DiagnosticsSink.Add(DiagnosticSeverity.Info, "App", $"Imported hosts from {file.Name} ({Hosts.Count} hosts)");
            StatusText = $"Imported {Hosts.Count} host{(Hosts.Count == 1 ? string.Empty : "s")} from {file.Name}";

            if (wasRunning && Hosts.Any(h => h.IsEnabled))
            {
                StartAllMonitoring();
            }
        }
        catch (Exception ex)
        {
            StatusText = $"Import failed: {ex.Message}";
            DiagnosticsSink.Add(DiagnosticSeverity.Error, "App", $"Failed to import hosts: {ex.Message}");
        }
    }

    [RelayCommand]
    private async Task ExportHostsAsync()
    {
        if (_window is null)
        {
            return;
        }

        try
        {
            var documentsFolder = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
            var picker = new WinAppPickers.FileSavePicker(_window.AppWindow.Id)
            {
                SettingsIdentifier = "SonarPing.HostsExport",
                SuggestedStartLocation = WinAppPickers.PickerLocationId.DocumentsLibrary,
                DefaultFileExtension = ".json",
                SuggestedFileName = $"sonarping-hosts-{DateTime.Now:yyyyMMdd}"
            };
            if (!string.IsNullOrWhiteSpace(documentsFolder) && Directory.Exists(documentsFolder))
            {
                picker.SuggestedStartFolder = documentsFolder;
            }

            picker.FileTypeChoices.Add("SonarPing Hosts (JSON)", [".json"]);

            var file = await picker.PickSaveFileAsync();
            if (file is null)
            {
                return;
            }

            await _settingsService.ExportHostsAsync(file.Path, Hosts.Select(h => h.Config));
            var fileName = Path.GetFileName(file.Path);
            StatusText = $"Exported {Hosts.Count} host{(Hosts.Count == 1 ? string.Empty : "s")} to {fileName}";
            DiagnosticsSink.Add(DiagnosticSeverity.Info, "App", $"Exported hosts to {fileName}");
        }
        catch (Exception ex)
        {
            StatusText = $"Export hosts failed: {ex.Message}";
            DiagnosticsSink.Add(DiagnosticSeverity.Error, "App", $"Failed to export hosts: {ex.Message}");
        }
    }

    private bool CanExportSelectedCharts() => !IsExporting && _window is not null && ChartCards.Count > 0;

    private void NotifyExportCommandsChanged()
    {
        OnPropertyChanged(nameof(CanExport));
        ExportSelectedChartsCommand.NotifyCanExecuteChanged();
        ExportChartImageCommand.NotifyCanExecuteChanged();
        CopyChartImageCommand.NotifyCanExecuteChanged();
    }

    private List<HostChartViewModel> GetExportTargetCharts()
    {
        // Export explicitly checked charts; if none checked, default to all currently charted hosts.
        var selected = ChartCards.Where(c => c.Host.IsSelectedForExport).ToList();
        return selected.Count > 0 ? selected : ChartCards.ToList();
    }

    [RelayCommand(CanExecute = nameof(CanExportSelectedCharts))]
    private async Task ExportSelectedChartsAsync()
    {
        if (_window is null || IsExporting || ChartCards.Count == 0)
        {
            return;
        }

        try
        {
            IsExporting = true;
            NotifyExportCommandsChanged();

            var targetHosts = GetExportTargetCharts().Select(c => c.Host.Config).ToList();

            var useLocalTime = false;
            if (_window.Content?.XamlRoot is { } xamlRoot)
            {
                var tzDialog = new ContentDialog
                {
                    Title = "Export timestamps",
                    Content = $"Exporting {targetHosts.Count} host{(targetHosts.Count == 1 ? string.Empty : "s")} for the current chart viewport.\nChoose the timezone for exported timestamps:",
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
            InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(_window));
            picker.SettingsIdentifier = "SonarPing.ExportData";
            picker.SuggestedStartLocation = PickerLocationId.DocumentsLibrary;
            picker.SuggestedFileName = $"sonarping-{DateTime.Now:yyyyMMdd-HHmmss}";
            picker.FileTypeChoices.Add("CSV", [".csv"]);
            picker.FileTypeChoices.Add("JSON", [".json"]);

            var file = await picker.PickSaveFileAsync();
            if (file is null)
            {
                return;
            }

            var count = await _export.ExportAsync(
                file.Path,
                targetHosts,
                Timeline.ViewportStart,
                Timeline.ViewportEnd,
                useLocalTime);

            var tzLabel = useLocalTime ? "local time" : "UTC";
            StatusText = $"Exported {count} samples ({targetHosts.Count} host{(targetHosts.Count == 1 ? string.Empty : "s")}, {tzLabel})";
            DiagnosticsSink.Add(
                DiagnosticSeverity.Info,
                "App",
                $"Exported {file.Name}: {count} samples across {targetHosts.Count} host(s) ({tzLabel})");
        }
        catch (Exception ex)
        {
            StatusText = $"Export failed: {ex.Message}";
            DiagnosticsSink.Add(DiagnosticSeverity.Error, "App", $"Export failed: {ex.Message}");
        }
        finally
        {
            IsExporting = false;
            NotifyExportCommandsChanged();
        }
    }

    [RelayCommand(CanExecute = nameof(CanExportSelectedCharts))]
    private async Task ExportChartImageAsync()
    {
        if (_window is null || IsExporting || ChartCards.Count == 0)
        {
            return;
        }

        try
        {
            IsExporting = true;
            NotifyExportCommandsChanged();

            // Capture before opening the picker so live charts don't drift while browsing folders.
            var capture = CaptureTargetChartSlices();
            if (capture.Slices.Count == 0)
            {
                StatusText = "No chart visuals available to export.";
                return;
            }

            var picker = new FileSavePicker();
            InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(_window));
            picker.SettingsIdentifier = "SonarPing.ExportImage";
            picker.SuggestedStartLocation = PickerLocationId.PicturesLibrary;
            var namePart = capture.Slices.Count == 1
                ? SanitizeFileNamePart(capture.Slices[0].DisplayName)
                : "charts";
            picker.SuggestedFileName = $"sonarping-{namePart}-{DateTime.Now:yyyyMMdd-HHmmss}";
            picker.FileTypeChoices.Add("PNG image", [".png"]);
            picker.FileTypeChoices.Add("JPEG image", [".jpg", ".jpeg"]);

            var file = await picker.PickSaveFileAsync();
            if (file is null)
            {
                return;
            }

            var ext = Path.GetExtension(file.Path).ToLowerInvariant();
            var format = ext is ".jpg" or ".jpeg" ? SKEncodedImageFormat.Jpeg : SKEncodedImageFormat.Png;
            var imageBytes = await Task.Run(() =>
                ChartImageComposer.Compose(capture.Slices, capture.FromUtc, capture.ToUtc, capture.IsDarkTheme, format));

            await File.WriteAllBytesAsync(file.Path, imageBytes);

            var count = capture.Slices.Count;
            StatusText = $"Saved {file.Name} ({count} chart{(count == 1 ? string.Empty : "s")})";
            DiagnosticsSink.Add(
                DiagnosticSeverity.Info,
                "App",
                $"Saved chart image {file.Name} ({count} host{(count == 1 ? string.Empty : "s")})");
        }
        catch (Exception ex)
        {
            StatusText = $"Image export failed: {ex.Message}";
            DiagnosticsSink.Add(DiagnosticSeverity.Error, "App", $"Image export failed: {ex.Message}");
        }
        finally
        {
            IsExporting = false;
            NotifyExportCommandsChanged();
        }
    }

    [RelayCommand(CanExecute = nameof(CanExportSelectedCharts))]
    private async Task CopyChartImageAsync()
    {
        if (_window is null || IsExporting || ChartCards.Count == 0)
        {
            return;
        }

        try
        {
            IsExporting = true;
            NotifyExportCommandsChanged();

            var capture = CaptureTargetChartSlices();
            if (capture.Slices.Count == 0)
            {
                StatusText = "No chart visuals available to copy.";
                return;
            }

            var pngBytes = await Task.Run(() =>
                ChartImageComposer.Compose(capture.Slices, capture.FromUtc, capture.ToUtc, capture.IsDarkTheme, SKEncodedImageFormat.Png));

            var stream = new InMemoryRandomAccessStream();
            using (var writer = new DataWriter(stream.GetOutputStreamAt(0)))
            {
                writer.WriteBytes(pngBytes);
                await writer.StoreAsync();
                writer.DetachStream();
            }

            stream.Seek(0);
            var package = new DataPackage();
            package.SetBitmap(RandomAccessStreamReference.CreateFromStream(stream));
            Clipboard.SetContent(package);
            try
            {
                Clipboard.Flush();
            }
            catch
            {
                // Keep live clipboard data if another process temporarily holds the clipboard.
            }

            var count = capture.Slices.Count;
            StatusText = $"Copied chart image to clipboard ({count} chart{(count == 1 ? string.Empty : "s")})";
            DiagnosticsSink.Add(
                DiagnosticSeverity.Info,
                "App",
                $"Copied chart image to clipboard ({count} host{(count == 1 ? string.Empty : "s")})");
        }
        catch (Exception ex)
        {
            StatusText = $"Copy image failed: {ex.Message}";
            DiagnosticsSink.Add(DiagnosticSeverity.Error, "App", $"Copy image failed: {ex.Message}");
        }
        finally
        {
            IsExporting = false;
            NotifyExportCommandsChanged();
        }
    }

    private (List<ChartImageSlice> Slices, DateTimeOffset FromUtc, DateTimeOffset ToUtc, bool IsDarkTheme) CaptureTargetChartSlices()
    {
        var targets = GetExportTargetCharts();
        var fromUtc = Timeline.ViewportStart;
        var toUtc = Timeline.ViewportEnd;
        var isDark = targets.Count > 0 && targets[0].IsDarkTheme;
        var width = targets.Count > 0 ? targets.Max(c => c.PreferredExportWidth) : 1200;

        var slices = new List<ChartImageSlice>(targets.Count);
        foreach (var card in targets)
        {
            var height = card.PreferredExportHeight;
            var png = card.CapturePlotPng(width, height);
            if (png is null)
            {
                continue;
            }

            var c = card.Host.StatusBrush.Color;
            var argb = ((uint)c.A << 24) | ((uint)c.R << 16) | ((uint)c.G << 8) | c.B;
            var endpoint = string.IsNullOrWhiteSpace(card.Host.ResolvedIp)
                ? card.Host.Address
                : card.Host.ResolvedIp;

            slices.Add(new ChartImageSlice(
                card.Host.DisplayName,
                card.Host.ProbeTag,
                endpoint,
                card.ViewportStatsText,
                argb,
                png,
                width,
                height));
        }

        return (slices, fromUtc, toUtc, isDark);
    }

    private static string SanitizeFileNamePart(string value)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var chars = new char[value.Length];
        var len = 0;
        var prevDash = false;
        foreach (var ch in value.Trim())
        {
            var isBad = char.IsWhiteSpace(ch) || Array.IndexOf(invalid, ch) >= 0;
            if (isBad)
            {
                if (!prevDash && len > 0)
                {
                    chars[len++] = '-';
                    prevDash = true;
                }
            }
            else
            {
                chars[len++] = ch;
                prevDash = false;
            }

            if (len >= 40)
            {
                break;
            }
        }

        var result = new string(chars, 0, len).Trim('-');
        return string.IsNullOrEmpty(result) ? "chart" : result;
    }

    private void RefreshStatusMetrics()
    {
        var total = Hosts.Count;
        var online = Hosts.Count(h => h.HealthState is HostHealthState.Good or HostHealthState.Warning);
        var degraded = Hosts.Any(h => h.HealthState is HostHealthState.Offline or HostHealthState.Warning);
        var charted = ChartCards.Count;

        HostSummaryText = $"{online}/{total} online · {charted} charted";
        StatusDotBrush = !IsRunning
            ? StoppedBrush
            : degraded
                ? RunningWarnBrush
                : RunningGoodBrush;

        var bytes = _db.GetDatabaseSizeBytes();
        DbSizeText = bytes >= 1024 * 1024
            ? $"DB: {bytes / (1024.0 * 1024.0):0.0} MB"
            : $"DB: {Math.Max(1, bytes / 1024)} KB";
    }

    private void MarkDirtyAndSaveSettings() => PersistSettings();

    public void PersistSettings()
    {
        if (_suppressPersistence || _disposed)
        {
            return;
        }

        var s = _settingsService.Current;
        s.AppTheme = AppTheme;
        s.IsLeftPaneVisible = IsLeftPaneVisible;
        s.LeftPaneWidth = LeftPaneWidth;
        s.IsDiagnosticsPaneVisible = IsDiagnosticsPaneVisible;
        s.DiagnosticsPaneHeight = DiagnosticsPaneHeight;
        s.IsToolbarVisible = IsToolbarVisible;
        s.IsStatusBarVisible = IsStatusBarVisible;
        s.DefaultChartHeight = DefaultChartHeight;
        s.ActiveWorkspacePath = null;
        s.Hosts = Hosts.Select(h => h.Config.Clone()).ToList();
        _settingsService.Save(s);
    }

    partial void OnIsRunningChanged(bool value)
    {
        OnPropertyChanged(nameof(StartStopLabel));
        OnPropertyChanged(nameof(StartStopGlyph));
    }

    partial void OnHostSearchTextChanged(string value)
    {
        OnPropertyChanged(nameof(CanReorderHosts));
        RefreshFilteredHosts();
    }
    partial void OnIsLeftPaneVisibleChanged(bool value) => PersistSettings();
    partial void OnIsDiagnosticsPaneVisibleChanged(bool value) => PersistSettings();
    partial void OnIsToolbarVisibleChanged(bool value) => PersistSettings();
    partial void OnIsStatusBarVisibleChanged(bool value) => PersistSettings();
    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }

        PersistSettings();
        _disposed = true;
        _statusTimer.Stop();

        _coordinator.SampleRecorded -= OnSampleRecorded;
        _coordinator.DiagnosticRecorded -= OnDiagnosticRecorded;
        _tray.JumpToTimeRequested -= OnTrayJumpToTime;

        foreach (var card in ChartCards)
        {
            card.Dispose();
        }

        ChartCards.Clear();
        _tray.Dispose();
        _notifications.Dispose();
        await _coordinator.DisposeAsync();
    }
}
