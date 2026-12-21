using System.Diagnostics;
using System.Reflection;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Navigation;
using SonarPing.Dialogs;
using SonarPing.Models;
using SonarPing.ViewModels;
using SonarPing.Views;

namespace SonarPing;

public sealed partial class MainPage : Page
{
    private ScrollViewer? _logScrollViewer;
    private ItemsStackPanel? _logItemsPanel;
    private DispatcherQueueTimer? _hostScrollTimer;
    private HostViewModel? _pendingScrollHost;
    private DateTime _suppressHostClickUntilUtc;
    private SubnetScanWindow? _scanWindow;

    public MainViewModel ViewModel { get; private set; } = null!;

    public MainPage()
    {
        InitializeComponent();
        // Ctrl+, — VirtualKey lacks OemComma on this target; 0xBC is VK_OEM_COMMA.
        AppSettingsMenuItem.KeyboardAccelerators.Add(new KeyboardAccelerator
        {
            Key = (Windows.System.VirtualKey)0xBC,
            Modifiers = Windows.System.VirtualKeyModifiers.Control
        });
        Loaded += MainPage_Loaded;
    }

    public Visibility BoolToVis(bool value) => value ? Visibility.Visible : Visibility.Collapsed;

    private void MainPage_Loaded(object sender, RoutedEventArgs e)
    {
        EnsureLogScrollHooks();
        ApplyScrollMode();
        ApplyPaneDimensions();
        SyncZoomButtons();
        SyncStartStopButton();
        SyncThemeMenuChecks();
        ActualThemeChanged += (_, _) =>
        {
            SyncZoomButtons();
            SyncStartStopButton();
        };
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        if (e.Parameter is not MainViewModel vm)
        {
            return;
        }

        if (ViewModel is not null)
        {
            ViewModel.PropertyChanged -= ViewModel_PropertyChanged;
            ViewModel.Timeline.PropertyChanged -= Timeline_PropertyChanged;
        }

        ViewModel = vm;
        ViewModel.PropertyChanged += ViewModel_PropertyChanged;
        ViewModel.Timeline.PropertyChanged += Timeline_PropertyChanged;

        Bindings.Update();
        ApplyPaneDimensions();
        SyncZoomButtons();
        SyncStartStopButton();
        SyncThemeMenuChecks();
        ApplyScrollMode();
    }

    private void ViewModel_PropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(MainViewModel.IsLeftPaneVisible)
            or nameof(MainViewModel.LeftPaneWidth)
            or nameof(MainViewModel.IsDiagnosticsPaneVisible)
            or nameof(MainViewModel.DiagnosticsPaneHeight))
        {
            ApplyPaneDimensions();
        }
        else if (e.PropertyName == nameof(MainViewModel.AppTheme))
        {
            SyncThemeMenuChecks();
        }
        else if (e.PropertyName == nameof(MainViewModel.IsRunning))
        {
            SyncStartStopButton();
        }
    }

    private void Timeline_PropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ChartTimelineCoordinator.SelectedZoom))
        {
            SyncZoomButtons();
        }
    }


    private void ApplyPaneDimensions()
    {
        if (ViewModel is null)
        {
            return;
        }

        LeftPaneColumn.Width = ViewModel.IsLeftPaneVisible
            ? new GridLength(Math.Clamp(ViewModel.LeftPaneWidth, 180, 560))
            : new GridLength(0);

        DiagnosticsRow.Height = ViewModel.IsDiagnosticsPaneVisible
            ? new GridLength(Math.Clamp(ViewModel.DiagnosticsPaneHeight, 110, 520))
            : new GridLength(0);
    }

    private void OnLeftSplitterDragDelta(object? sender, double delta)
    {
        if (ViewModel is null)
        {
            return;
        }

        var next = Math.Clamp(LeftPaneColumn.Width.Value + delta, 180, 560);
        LeftPaneColumn.Width = new GridLength(next);
        ViewModel.LeftPaneWidth = next;
    }

    private void OnDiagnosticsSplitterDragDelta(object? sender, double delta)
    {
        if (ViewModel is null)
        {
            return;
        }

        // Dragging splitter down decreases bottom diagnostics pane height
        var next = Math.Clamp(DiagnosticsRow.Height.Value - delta, 110, 520);
        DiagnosticsRow.Height = new GridLength(next);
        ViewModel.DiagnosticsPaneHeight = next;
    }

    private void OnSplitterDragCompleted(object? sender, EventArgs e)
    {
        ViewModel?.PersistSettings();
    }

    private void OnCollapseLeftPaneClick(object sender, RoutedEventArgs e)
    {
        if (ViewModel is not null)
        {
            ViewModel.IsLeftPaneVisible = false;
        }
    }

    private void OnCollapseDiagnosticsClick(object sender, RoutedEventArgs e)
    {
        if (ViewModel is not null)
        {
            ViewModel.IsDiagnosticsPaneVisible = false;
        }
    }

    private void OnStatusDiagnosticsBadgeClick(object sender, RoutedEventArgs e)
    {
        if (ViewModel is not null)
        {
            ViewModel.IsDiagnosticsPaneVisible = true;
        }
    }

    private void ZoomSegment_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel is null || sender is not FrameworkElement { Tag: string token })
        {
            return;
        }

        ViewModel.Timeline.SetZoomCommand.Execute(token);
        SyncZoomButtons();
    }

    private void SyncZoomButtons()
    {
        if (ViewModel is null)
        {
            return;
        }

        var selected = ViewModel.Timeline.SelectedZoom;
        ApplyZoomAppearance(Zoom10mButton, selected == "10m");
        ApplyZoomAppearance(Zoom1hButton, selected == "1h");
        ApplyZoomAppearance(Zoom4hButton, selected == "4h");
        ApplyZoomAppearance(Zoom24hButton, selected == "24h");
        ApplyZoomAppearance(Zoom7dButton, selected == "7d");
    }

    private void ApplyZoomAppearance(Button button, bool selected)
    {
        // Prefer ThemeResource styles over code-assigned brushes so selected blue
        // matches the Go Live button (AccentFillColorDefaultBrush).
        var styleKey = selected ? "ZoomSegmentSelectedButtonStyle" : "ZoomSegmentButtonStyle";
        if (Resources.TryGetValue(styleKey, out var styleObj) && styleObj is Style style)
        {
            button.Style = style;
        }

        button.ClearValue(Control.BackgroundProperty);
        button.ClearValue(Control.ForegroundProperty);
    }

    private void SyncStartStopButton()
    {
        if (ViewModel is null)
        {
            return;
        }

        var styleKey = ViewModel.IsRunning ? "StartStopRunningButtonStyle" : "StartStopStoppedButtonStyle";
        if (Resources.TryGetValue(styleKey, out var styleObj) && styleObj is Style style)
        {
            StartStopButton.Style = style;
        }

        StartStopButton.ClearValue(Control.BackgroundProperty);
        StartStopButton.ClearValue(Control.ForegroundProperty);
    }

    private void SyncThemeMenuChecks()
    {
        if (ViewModel is null)
        {
            return;
        }

        ThemeSystemItem.IsChecked = ViewModel.AppTheme == "System";
        ThemeLightItem.IsChecked = ViewModel.AppTheme == "Light";
        ThemeDarkItem.IsChecked = ViewModel.AppTheme == "Dark";
    }

    private void OnThemeRadioClick(object sender, RoutedEventArgs e)
    {
        if (ViewModel is not null && sender is FrameworkElement { Tag: string theme })
        {
            ViewModel.SetTheme(theme);
        }
    }

    private void OnResetLayoutClick(object sender, RoutedEventArgs e) => ViewModel?.ResetLayout();

    private void OnExitClick(object sender, RoutedEventArgs e) => ViewModel?.RequestExit();

    private async void OnAddHostClick(object sender, RoutedEventArgs e)
    {
        if (ViewModel is null || XamlRoot is null)
        {
            return;
        }

        var created = await HostEditorDialog.ShowAsync(XamlRoot, ViewModel.CurrentSettings);
        if (created is not null)
        {
            await ViewModel.AddHostAsync(created);
        }
    }

    private void OnScanForHostsClick(object sender, RoutedEventArgs e)
    {
        if (ViewModel is null)
        {
            return;
        }

        if (_scanWindow is not null)
        {
            _scanWindow.Activate();
            return;
        }

        var scanVm = new SubnetScanViewModel(
            () => ViewModel.Hosts.Select(h => h.Config).ToList(),
            async cfg => await ViewModel.AddHostAsync(cfg),
            ViewModel.CurrentSettings);

        _scanWindow = new SubnetScanWindow(scanVm, ViewModel, ViewModel.OwnerWindow);
        _scanWindow.Closed += (_, _) => _scanWindow = null;
        _scanWindow.Activate();
    }

    private async void OnEditSelectedHostClick(object sender, RoutedEventArgs e)
    {
        if (ViewModel is null || XamlRoot is null)
        {
            return;
        }

        if (ViewModel.SelectedHost is not { } host)
        {
            OnAppSettingsClick(sender, e);
            return;
        }

        var updated = await HostEditorDialog.ShowAsync(XamlRoot, ViewModel.CurrentSettings, host.Config);
        if (updated is not null)
        {
            await ViewModel.UpdateHostAsync(host, updated);
        }
    }

    private void OnHostsDragItemsCompleted(ListViewBase sender, DragItemsCompletedEventArgs args)
    {
        if (ViewModel is null || args.DropResult != Windows.ApplicationModel.DataTransfer.DataPackageOperation.Move)
        {
            return;
        }

        // Read sender.Items because WinUI 3 may fire DragItemsCompleted before the bound
        // ObservableCollection reflects the post-drop order.
        var ordered = sender.Items.OfType<HostViewModel>().ToList();
        ViewModel.ApplyHostOrder(ordered);
        if (args.Items.FirstOrDefault() is HostViewModel dragged)
        {
            ViewModel.SelectedHost = dragged;
        }
    }

    private void OnHostsListItemClick(object sender, ItemClickEventArgs e)
    {
        if (ViewModel is null || e.ClickedItem is not HostViewModel host || !host.IsCharted)
        {
            return;
        }

        if (DateTime.UtcNow < _suppressHostClickUntilUtc)
        {
            return;
        }

        ScheduleScrollChartCardIntoView(host);
    }

    private void ScheduleScrollChartCardIntoView(HostViewModel host)
    {
        _pendingScrollHost = host;
        if (_hostScrollTimer is null)
        {
            _hostScrollTimer = DispatcherQueue.CreateTimer();
            _hostScrollTimer.Interval = TimeSpan.FromMilliseconds(250);
            _hostScrollTimer.IsRepeating = false;
            _hostScrollTimer.Tick += (_, _) =>
            {
                var target = _pendingScrollHost;
                _pendingScrollHost = null;
                if (target is not null && target.IsCharted)
                {
                    ScrollChartCardIntoView(target);
                }
            };
        }

        _hostScrollTimer.Stop();
        _hostScrollTimer.Start();
    }

    private void ScrollChartCardIntoView(HostViewModel host)
    {
        var card = ViewModel?.ChartCards.FirstOrDefault(c => ReferenceEquals(c.Host, host));
        if (card is null)
        {
            return;
        }

        if (ChartCardsItemsControl.ContainerFromItem(card) is FrameworkElement element)
        {
            element.StartBringIntoView(new BringIntoViewOptions
            {
                AnimationDesired = true,
                VerticalAlignmentRatio = 0.0
            });
        }
    }

    private async void OnHostsListDoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
    {
        _hostScrollTimer?.Stop();
        _pendingScrollHost = null;
        _suppressHostClickUntilUtc = DateTime.UtcNow.AddMilliseconds(350);

        if (ViewModel?.SelectedHost is { } host && XamlRoot is not null)
        {
            var updated = await HostEditorDialog.ShowAsync(XamlRoot, ViewModel.CurrentSettings, host.Config);
            if (updated is not null)
            {
                await ViewModel.UpdateHostAsync(host, updated);
            }
        }
    }

    private async void OnContextEditHostClick(object sender, RoutedEventArgs e)
    {
        if (ViewModel is null || XamlRoot is null || sender is not FrameworkElement { Tag: HostViewModel host })
        {
            return;
        }

        var updated = await HostEditorDialog.ShowAsync(XamlRoot, ViewModel.CurrentSettings, host.Config);
        if (updated is not null)
        {
            await ViewModel.UpdateHostAsync(host, updated);
        }
    }

    private void OnContextToggleChartClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: HostViewModel host })
        {
            host.IsCharted = !host.IsCharted;
        }
    }

    private async void OnContextToggleEnabledClick(object sender, RoutedEventArgs e)
    {
        if (ViewModel is not null && sender is FrameworkElement { Tag: HostViewModel host })
        {
            await ViewModel.ToggleHostEnabledAsync(host);
        }
    }

    private void OnContextSimulateLossClick(object sender, RoutedEventArgs e)
    {
        if (ViewModel is not null && sender is FrameworkElement { Tag: HostViewModel host })
        {
            ViewModel.SimulateLossOnHost(host);
        }
    }

    private void OnContextSimulateLatencyClick(object sender, RoutedEventArgs e)
    {
        if (ViewModel is not null && sender is FrameworkElement { Tag: HostViewModel host })
        {
            ViewModel.SimulateLatencyOnHost(host);
        }
    }

    private async void OnContextRemoveHostClick(object sender, RoutedEventArgs e)
    {
        if (ViewModel is null || XamlRoot is null || sender is not FrameworkElement { Tag: HostViewModel host })
        {
            return;
        }

        var (samples, diagnostics) = ViewModel.CountHostData(host);
        var dialog = new ContentDialog
        {
            Title = "Remove host",
            Content =
                $"Remove {host.DisplayName}?\n\n" +
                $"This also permanently deletes stored ping samples ({samples:N0}) and diagnostics ({diagnostics:N0}) for this host.",
            PrimaryButtonText = "Remove",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close,
            XamlRoot = XamlRoot
        };

        var result = await dialog.ShowAsync();
        if (result != ContentDialogResult.Primary)
        {
            return;
        }

        await ViewModel.RemoveHostAsync(host);
    }

    private async void OnAppSettingsClick(object sender, RoutedEventArgs e)
    {
        if (ViewModel is null || XamlRoot is null)
        {
            return;
        }

        var saved = await AppSettingsDialog.ShowAsync(XamlRoot, ViewModel.CurrentSettings);
        if (saved)
        {
            ViewModel.ApplyAppSettings(ViewModel.CurrentSettings);
        }
    }

    private void OnOpenDataFolderClick(object sender, RoutedEventArgs e)
    {
        if (ViewModel is null)
        {
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = ViewModel.DataFolderPath,
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            ViewModel.StatusText = $"Could not open folder: {ex.Message}";
        }
    }

    private async void OnAboutClick(object sender, RoutedEventArgs e)
    {
        if (ViewModel is null || XamlRoot is null)
        {
            return;
        }

        var (version, author, company) = GetAppIdentity();

        var content = new StackPanel { Spacing = 8, MaxWidth = 420 };
        content.Children.Add(new TextBlock
        {
            Text = $"Version {version}\nAuthor: {author}\nCompany: {company}",
            TextWrapping = TextWrapping.Wrap
        });
        content.Children.Add(new TextBlock
        {
            Text = "Multi-host, multi-protocol network monitoring workbench (ICMP, TCP, SSH, Telnet, DNS, NTP, SNMPv2c, HTTP/S, gRPC) with subnet host scan, built with WinUI 3, ScottPlot 5, and SQLite.",
            TextWrapping = TextWrapping.Wrap
        });
        content.Children.Add(new TextBlock
        {
            Text = $"Local data: {ViewModel.DatabaseFilePath}\n(settings + hosts + telemetry)",
            FontFamily = new FontFamily("Cascadia Mono, Consolas"),
            FontSize = 11,
            IsTextSelectionEnabled = true,
            TextWrapping = TextWrapping.Wrap
        });

        var dialog = new ContentDialog
        {
            Title = "SonarPing",
            Content = content,
            PrimaryButtonText = "Open Data Folder",
            CloseButtonText = "Close",
            DefaultButton = ContentDialogButton.Close,
            XamlRoot = XamlRoot
        };

        var result = await dialog.ShowAsync();
        if (result == ContentDialogResult.Primary)
        {
            OnOpenDataFolderClick(sender, e);
        }
    }

    private void EnsureLogScrollHooks()
    {
        _logItemsPanel ??= FindDescendant<ItemsStackPanel>(LogList);
        if (_logScrollViewer is not null)
        {
            return;
        }

        _logScrollViewer = FindDescendant<ScrollViewer>(LogList);
        if (_logScrollViewer is not null)
        {
            _logScrollViewer.ViewChanged += LogScrollViewer_ViewChanged;
        }
    }

    private void LogScrollViewer_ViewChanged(object? sender, ScrollViewerViewChangedEventArgs e)
    {
        if (_logScrollViewer is null || e.IsIntermediate)
        {
            return;
        }

        ApplyScrollMode();
    }

    private void ApplyScrollMode()
    {
        EnsureLogScrollHooks();
        if (_logItemsPanel is null || ViewModel is null)
        {
            return;
        }

        if (_logScrollViewer is null)
        {
            _logItemsPanel.ItemsUpdatingScrollMode = ItemsUpdatingScrollMode.KeepLastItemInView;
            return;
        }

        var remaining = _logScrollViewer.ScrollableHeight - _logScrollViewer.VerticalOffset;
        _logItemsPanel.ItemsUpdatingScrollMode = remaining < 48
            ? ItemsUpdatingScrollMode.KeepLastItemInView
            : ItemsUpdatingScrollMode.KeepItemsInView;
    }

    private void OnDiagnosticsLatestClick(object sender, RoutedEventArgs e)
    {
        var items = ViewModel.Diagnostics.FilteredDiagnostics;
        if (items.Count == 0)
        {
            ApplyScrollMode();
            return;
        }

        var last = items[^1];
        ViewModel.Diagnostics.SelectedEntry = last;
        LogList.SelectedItem = last;
        LogList.ScrollIntoView(last);
        ApplyScrollMode();
    }

    private void OnDiagnosticItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is DiagnosticEntry entry)
        {
            ViewModel.Diagnostics.SelectedEntry = entry;
            ViewModel.JumpToDiagnostic(entry);
            if (ViewModel.SelectedHost is { } host)
            {
                ScheduleScrollChartCardIntoView(host);
            }
        }
    }

    private static (string Version, string Author, string Company) GetAppIdentity()
    {
        var asm = typeof(App).Assembly;
        var version = asm.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
            ?? asm.GetName().Version?.ToString(3)
            ?? "1.2.0";
        var plus = version.IndexOf('+');
        if (plus >= 0)
        {
            version = version[..plus];
        }

        var author = asm.GetCustomAttributes<AssemblyMetadataAttribute>()
                .FirstOrDefault(a => string.Equals(a.Key, "Authors", StringComparison.OrdinalIgnoreCase))
                ?.Value
            ?? "Kyran McGlasson";
        var company = asm.GetCustomAttribute<AssemblyCompanyAttribute>()?.Company
            ?? "McGlasson Gowling Pty Ltd";
        return (version, author, company);
    }

    private static T? FindDescendant<T>(DependencyObject root) where T : DependencyObject
    {
        if (root is T match)
        {
            return match;
        }

        var count = VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            var result = FindDescendant<T>(child);
            if (result is not null)
            {
                return result;
            }
        }

        return null;
    }
}
