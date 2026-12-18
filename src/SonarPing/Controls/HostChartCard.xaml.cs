using System.ComponentModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using SonarPing.ViewModels;

namespace SonarPing.Controls;

public sealed partial class HostChartCard : UserControl
{
    private HostChartViewModel? _boundChart;
    private bool _syncingCheck;

    public HostChartCard()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        BindTo(DataContext as HostChartViewModel);
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        if (IsLoaded)
        {
            return;
        }

        Unbind();
    }

    private void OnDataContextChanged(FrameworkElement sender, DataContextChangedEventArgs args)
    {
        if (IsLoaded)
        {
            BindTo(args.NewValue as HostChartViewModel);
        }
    }

    private void BindTo(HostChartViewModel? chart)
    {
        if (ReferenceEquals(_boundChart, chart))
        {
            return;
        }

        Unbind();
        if (chart is null)
        {
            return;
        }

        _boundChart = chart;
        _boundChart.PropertyChanged += OnChartPropertyChanged;
        _boundChart.Host.PropertyChanged += OnHostPropertyChanged;

        SyncHeaderAndHeight();
        _boundChart.Attach(PlotControl);
    }

    private void Unbind()
    {
        if (_boundChart is null)
        {
            return;
        }

        _boundChart.PropertyChanged -= OnChartPropertyChanged;
        _boundChart.Host.PropertyChanged -= OnHostPropertyChanged;
        _boundChart.Detach(PlotControl);
        _boundChart = null;
    }

    private void OnChartPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        SyncHeaderAndHeight();
    }

    private void OnHostPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        SyncHeaderAndHeight();
    }

    private void SyncHeaderAndHeight()
    {
        if (_boundChart is null)
        {
            return;
        }

        var host = _boundChart.Host;
        HostNameText.Text = host.DisplayName;
        ProbeTagText.Text = host.ProbeTag;
        IpText.Text = string.IsNullOrWhiteSpace(host.ResolvedIp) ? host.Address : host.ResolvedIp;
        StatusDot.Fill = host.StatusBrush;
        ToolTipService.SetToolTip(StatusDot, host.StatusTooltip);
        ViewportStatsText.Text = _boundChart.ViewportStatsText;
        PlotControl.Height = _boundChart.ChartHeight;

        _syncingCheck = true;
        try
        {
            SelectCheckBox.IsChecked = host.IsSelectedForExport;
        }
        finally
        {
            _syncingCheck = false;
        }

        // Subtle accent border when selected for export
        if (host.IsSelectedForExport
            && Application.Current.Resources.TryGetValue("AccentFillColorDefaultBrush", out var accent)
            && accent is Brush accentBrush)
        {
            CardBorder.BorderBrush = accentBrush;
        }
        else if (Application.Current.Resources.TryGetValue("CardStrokeColorDefaultBrush", out var normal)
                 && normal is Brush normalBrush)
        {
            CardBorder.BorderBrush = normalBrush;
        }
    }

    private void OnSelectCheckedChanged(object sender, RoutedEventArgs e)
    {
        if (_syncingCheck || _boundChart is null)
        {
            return;
        }

        _boundChart.Host.IsSelectedForExport = SelectCheckBox.IsChecked == true;
        SyncHeaderAndHeight();
    }

    private void OnUnpinClick(object sender, RoutedEventArgs e)
    {
        if (_boundChart is not null)
        {
            _boundChart.Host.IsCharted = false;
        }
    }
}
