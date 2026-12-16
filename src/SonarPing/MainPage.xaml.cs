using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Navigation;
using SonarPing.Models;
using SonarPing.ViewModels;

namespace SonarPing;

public sealed partial class MainPage : Page
{
    private ScrollViewer? _logScrollViewer;
    private ItemsStackPanel? _logItemsPanel;

    public MainViewModel ViewModel { get; private set; } = null!;

    public string StartStopLabel { get; private set; } = "Start";

    public MainPage()
    {
        InitializeComponent();
        Loaded += MainPage_Loaded;
    }

    private void MainPage_Loaded(object sender, RoutedEventArgs e)
    {
        EnsureLogScrollHooks();
        ApplyScrollMode();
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
            ViewModel.Diagnostics.PropertyChanged -= Diagnostics_PropertyChanged;
        }

        ViewModel = vm;
        StartStopLabel = ViewModel.IsRunning ? "Stop" : "Start";
        ViewModel.PropertyChanged += ViewModel_PropertyChanged;
        ViewModel.Diagnostics.PropertyChanged += Diagnostics_PropertyChanged;
        WarpDatePicker.Date = ViewModel.Chart.WarpDate.Date;
        Bindings.Update();
        ApplyScrollMode();
    }

    private void ViewModel_PropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(MainViewModel.IsRunning))
        {
            StartStopLabel = ViewModel.IsRunning ? "Stop" : "Start";
            Bindings.Update();
        }
    }

    private void Diagnostics_PropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(DiagnosticsViewModel.IsPaused) or nameof(DiagnosticsViewModel.PauseLabel))
        {
            ApplyScrollMode();
            Bindings.Update();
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

        if (ViewModel.Diagnostics.IsPaused)
        {
            _logItemsPanel.ItemsUpdatingScrollMode = ItemsUpdatingScrollMode.KeepItemsInView;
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

    private void OnDiagnosticItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is DiagnosticEntry entry)
        {
            ViewModel.Diagnostics.SelectedEntry = entry;
            ViewModel.JumpToDiagnostic(entry);
        }
    }

    private void WarpDatePicker_DateChanged(CalendarDatePicker sender, CalendarDatePickerDateChangedEventArgs args)
    {
        if (ViewModel is null)
        {
            return;
        }

        if (args.NewDate is DateTimeOffset dto)
        {
            ViewModel.Chart.WarpDate = dto;
        }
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
