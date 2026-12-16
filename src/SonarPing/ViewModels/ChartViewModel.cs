using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.UI.Xaml;
using ScottPlot;
using ScottPlot.WinUI;
using SonarPing.Data;
using SonarPing.Models;
using Color = ScottPlot.Color;

namespace SonarPing.ViewModels;

public partial class ChartViewModel : ObservableObject
{
    // Fluent SystemFillColorSuccess-ish green + soft fill under the line.
    private static readonly Color SeriesGreen = Color.FromHex("#107C10");
    private static readonly Color SeriesFill = Color.FromHex("#107C10").WithAlpha(0.28);
    private static readonly Color OutageFill = Color.FromHex("#C42B1C").WithAlpha(0.18);
    private static readonly Color OutageEdge = Color.FromHex("#C42B1C").WithAlpha(0.45);
    private static readonly Color NoDataFill = Color.FromHex("#8A8A8A").WithAlpha(0.10);
    private static readonly Color WarningLine = Color.FromHex("#9D5D00");

    /// <summary>Half of the 5s ping interval, used to give single-sample outages visible width.</summary>
    private static readonly double HalfSampleDays = TimeSpan.FromSeconds(2.5).TotalDays;

    /// <summary>
    /// Gaps larger than ~2× the 5s ping interval mean monitoring was stopped (or the app was closed),
    /// not packet loss — break the series and shade as "no data".
    /// </summary>
    private static readonly double NoDataGapDays = TimeSpan.FromSeconds(12).TotalDays;

    private readonly SampleRepository _samples;
    private readonly EventRepository _events;
    private WinUIPlot? _plotControl;
    private bool _isDarkTheme;

    [ObservableProperty]
    private DateTimeOffset _viewportStart = DateTimeOffset.UtcNow - TimeSpan.FromMinutes(10);

    [ObservableProperty]
    private TimeSpan _viewportWidth = TimeSpan.FromMinutes(10);

    [ObservableProperty]
    private string _viewportLabel = string.Empty;

    [ObservableProperty]
    private string _selectedZoom = "10m";

    public DateTimeOffset ViewportEnd => ViewportStart + ViewportWidth;

    public ChartViewModel(SampleRepository samples, EventRepository events)
    {
        _samples = samples;
        _events = events;
        UpdateLabel();
    }

    public void Attach(WinUIPlot plotControl)
    {
        if (_plotControl is not null)
        {
            _plotControl.ActualThemeChanged -= OnPlotThemeChanged;
        }

        _plotControl = plotControl;
        _plotControl.ActualThemeChanged += OnPlotThemeChanged;
        SyncThemeFromControl();
        ConfigureHorizontalOnlyInteraction(_plotControl);
        ApplyChrome(_plotControl.Plot);
        FollowLiveEdge();
    }

    /// <summary>
    /// Keep mouse drag / zoom on the time axis only — RTT scale stays auto-fitted.
    /// </summary>
    private static void ConfigureHorizontalOnlyInteraction(WinUIPlot plotControl)
    {
        // ScottPlot's WinUI "Save Image" menu crashes unpackaged desktop apps.
        plotControl.Menu = null;

        plotControl.UserInputProcessor.LeftClickDragPan(
            enable: true,
            horizontal: true,
            vertical: false);
        plotControl.UserInputProcessor.RightClickDragZoom(
            enable: true,
            horizontal: true,
            vertical: false);
    }

    private void OnPlotThemeChanged(FrameworkElement sender, object args)
    {
        SyncThemeFromControl();
        RefreshPlot();
    }

    private void SyncThemeFromControl()
    {
        if (_plotControl is null)
        {
            return;
        }

        var theme = _plotControl.ActualTheme;
        if (theme == ElementTheme.Default)
        {
            theme = Application.Current.RequestedTheme == ApplicationTheme.Dark
                ? ElementTheme.Dark
                : ElementTheme.Light;
        }

        _isDarkTheme = theme == ElementTheme.Dark;
    }

    public void FollowLiveEdge() => SetViewport(DateTimeOffset.UtcNow - ViewportWidth);

    public void CenterOn(DateTimeOffset instantUtc) =>
        SetViewport(instantUtc - TimeSpan.FromTicks(ViewportWidth.Ticks / 2));

    public void OnSample(PingSample sample)
    {
        try
        {
            var liveEdge = DateTimeOffset.UtcNow - ViewportWidth;
            if (Math.Abs((ViewportStart - liveEdge).TotalSeconds) < 15)
            {
                SetViewport(liveEdge);
                return;
            }

            if (sample.TimestampUtc >= ViewportStart && sample.TimestampUtc <= ViewportEnd)
            {
                RefreshPlot();
            }
        }
        catch
        {
            // Never let chart rendering issues take down the app.
        }
    }

    public void SetViewport(DateTimeOffset startUtc)
    {
        try
        {
            ViewportStart = startUtc;
            UpdateLabel();
            RefreshPlot();
        }
        catch
        {
            // Ignore chart rebuild failures.
        }
    }

    private void RefreshPlot()
    {
        if (_plotControl is null)
        {
            return;
        }

        var plot = _plotControl.Plot;
        plot.Clear();
        ApplyChrome(plot);

        var data = _samples.GetInRange(ViewportStart, ViewportEnd);
        var xs = new List<double>(data.Count);
        var ys = new List<double>(data.Count);
        var failed = new List<bool>(data.Count);

        foreach (var sample in data)
        {
            xs.Add(sample.TimestampUtc.UtcDateTime.ToOADate());
            failed.Add(!sample.Success);
            if (sample.Success && sample.RttMs is long rtt && rtt >= 0)
            {
                ys.Add(rtt);
            }
            else
            {
                // Gaps across NaN — packet loss / outage breaks the line.
                ys.Add(double.NaN);
            }
        }

        // App stop→start / missing samples → neutral "no data" band (not an outage).
        AddNoDataRegions(plot, xs);

        // Continuous failed-sample runs → light red region (instead of a dashed critical line).
        AddOutageRegions(plot, xs, failed);

        // Green RTT line + soft fill to the axis (break on NaN and on long time gaps).
        AddRttSeries(plot, xs, ys);

        // High-latency warnings stay as dashed markers; outages are the red regions above.
        foreach (var evt in _events.GetInRange(ViewportStart, ViewportEnd))
        {
            if (evt.Kind != EventKind.HighLatency)
            {
                continue;
            }

            var marker = plot.Add.VerticalLine(evt.TimestampUtc.UtcDateTime.ToOADate());
            marker.Color = WarningLine;
            marker.LineWidth = 1.25f;
            marker.LinePattern = LinePattern.DenselyDashed;
        }

        plot.Axes.Bottom.TickGenerator = new ScottPlot.TickGenerators.DateTimeAutomatic();
        plot.Axes.SetLimitsX(ViewportStart.UtcDateTime.ToOADate(), ViewportEnd.UtcDateTime.ToOADate());

        var finite = ys.Where(v => !double.IsNaN(v)).ToArray();
        var max = finite.Length == 0 ? 100 : Math.Max(10, finite.Max() * 1.15);
        plot.Axes.SetLimitsY(0, max);

        // Re-lock Y after fitting so wheel / residual gestures can't drift the RTT scale.
        plot.Axes.Rules.Clear();
        plot.Axes.Rules.Add(new ScottPlot.AxisRules.LockedVertical(plot.Axes.Left, 0, max));

        _plotControl.Refresh();
    }

    private static void AddNoDataRegions(Plot plot, IReadOnlyList<double> xs)
    {
        for (var i = 1; i < xs.Count; i++)
        {
            var gap = xs[i] - xs[i - 1];
            if (gap <= NoDataGapDays)
            {
                continue;
            }

            var span = plot.Add.HorizontalSpan(xs[i - 1], xs[i]);
            span.FillColor = NoDataFill;
            span.LineWidth = 0;
        }
    }

    private static void AddOutageRegions(Plot plot, IReadOnlyList<double> xs, IReadOnlyList<bool> failed)
    {
        var i = 0;
        while (i < failed.Count)
        {
            if (!failed[i])
            {
                i++;
                continue;
            }

            var start = i;
            while (i < failed.Count && failed[i])
            {
                i++;
            }

            var end = i - 1;

            // Don't paint red over a stop/start hole — only tight failure clusters.
            if (xs[end] - xs[start] > NoDataGapDays)
            {
                continue;
            }

            var x1 = xs[start] - HalfSampleDays;
            var x2 = xs[end] + HalfSampleDays;
            if (x2 <= x1)
            {
                x2 = x1 + HalfSampleDays;
            }

            var span = plot.Add.HorizontalSpan(x1, x2);
            span.FillColor = OutageFill;
            span.LineColor = OutageEdge;
            span.LineWidth = 1;
            span.LinePattern = LinePattern.DenselyDashed;
        }
    }

    private static void AddRttSeries(Plot plot, IReadOnlyList<double> xs, IReadOnlyList<double> ys)
    {
        var i = 0;
        var firstSegment = true;
        while (i < ys.Count)
        {
            while (i < ys.Count && double.IsNaN(ys[i]))
            {
                i++;
            }

            if (i >= ys.Count)
            {
                break;
            }

            var start = i;
            i++;
            while (i < ys.Count && !double.IsNaN(ys[i]) && xs[i] - xs[i - 1] <= NoDataGapDays)
            {
                i++;
            }

            var length = i - start;
            var segX = new double[length];
            var segY = new double[length];
            for (var j = 0; j < length; j++)
            {
                segX[j] = xs[start + j];
                segY[j] = ys[start + j];
            }

            // Explicit area between the curve and y=0 (Scatter.FillYAbove/Below is easy to invert).
            if (length >= 2)
            {
                var baseline = new double[length];
                var area = plot.Add.FillY(segX, segY, baseline);
                area.FillStyle.Color = SeriesFill;
                area.LineStyle.Width = 0;
            }

            var scatter = plot.Add.Scatter(segX, segY);
            scatter.Color = SeriesGreen;
            scatter.LineWidth = 1.0f;
            scatter.MarkerSize = length == 1 ? 4 : 0;
            scatter.ConnectStyle = ConnectStyle.Straight;
            if (firstSegment)
            {
                scatter.LegendText = "RTT (ms)";
                firstSegment = false;
            }
        }
    }

    private void ApplyChrome(Plot plot)
    {
        // Match WinUI Fluent card / layer surfaces instead of a stark plot box.
        if (_isDarkTheme)
        {
            plot.FigureBackground.Color = Color.FromHex("#2C2C2C"); // LayerFillColorDefault
            plot.DataBackground.Color = Color.FromHex("#2C2C2C");
            plot.Axes.Color(Color.FromHex("#9A9A9A"));
            plot.Grid.MajorLineColor = Color.FromHex("#3F3F3F");
        }
        else
        {
            plot.FigureBackground.Color = Color.FromHex("#FFFFFF"); // CardBackgroundFillColorDefault
            plot.DataBackground.Color = Color.FromHex("#FFFFFF");
            plot.Axes.Color(Color.FromHex("#5C5C5C")); // TextFillColorSecondary
            plot.Grid.MajorLineColor = Color.FromHex("#E8E8E8");
        }

        plot.Grid.MinorLineColor = Colors.Transparent;
        plot.Axes.Bottom.Label.Text = string.Empty;
        plot.Axes.Left.Label.Text = "ms";
        plot.Axes.Left.Label.FontSize = 11;
        plot.Axes.Bottom.TickLabelStyle.FontSize = 11;
        plot.Axes.Left.TickLabelStyle.FontSize = 11;
        plot.Axes.FrameWidth(1);
        plot.Axes.FrameColor(plot.Grid.MajorLineColor);
        plot.Legend.IsVisible = false;
        plot.Title(string.Empty);
    }

    private void UpdateLabel()
    {
        var localStart = ViewportStart.ToLocalTime();
        var localEnd = ViewportEnd.ToLocalTime();
        ViewportLabel = $"{localStart:yyyy-MM-dd HH:mm:ss} → {localEnd:HH:mm:ss}";
    }

    [RelayCommand]
    private void GoLive() => FollowLiveEdge();

    [RelayCommand]
    private void SetZoom(string token)
    {
        var width = token switch
        {
            "10m" => TimeSpan.FromMinutes(10),
            "1h" => TimeSpan.FromHours(1),
            "4h" => TimeSpan.FromHours(4),
            _ => ViewportWidth
        };

        SelectedZoom = token;
        var end = ViewportEnd;
        ViewportWidth = width;

        // Keep the right edge anchored so zooming feels like a time-window change.
        SetViewport(end - width);
    }
}
