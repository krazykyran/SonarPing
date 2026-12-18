using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Input;
using ScottPlot;
using ScottPlot.Interactivity.UserActionResponses;
using ScottPlot.Plottables;
using ScottPlot.WinUI;
using SonarPing.Data;
using SonarPing.Models;
using Windows.System;
using Color = ScottPlot.Color;

namespace SonarPing.ViewModels;

/// <summary>
/// Per-host ScottPlot chart controller participating in the synchronized ChartTimelineCoordinator.
/// Includes spike-preserving downsampling for 24h / 7d windows and LocalTimeFromUtcTickGenerator.
/// </summary>
public sealed partial class HostChartViewModel : ObservableObject, IDisposable
{
    private static readonly Color SeriesGreen = Color.FromHex("#107C10");
    private static readonly Color SeriesFill = Color.FromHex("#107C10").WithAlpha(0.28);
    private static readonly Color OutageFill = Color.FromHex("#C42B1C").WithAlpha(0.18);
    private static readonly Color OutageEdge = Color.FromHex("#C42B1C").WithAlpha(0.45);
    private static readonly Color NoDataFill = Color.FromHex("#8A8A8A").WithAlpha(0.10);
    private static readonly Color WarningLine = Color.FromHex("#9D5D00");
    private static readonly Color ThresholdLineLight = Color.FromHex("#9D5D00").WithAlpha(0.42);
    private static readonly Color ThresholdLineDark = Color.FromHex("#E09F24").WithAlpha(0.40);

    private const float HoverSnapPixels = 28;
    private const float HoverLabelPadding = 4f;
    private const int DownsampleThreshold = 2000;
    private const int DownsampleBuckets = 700;
    private const double MinYMaxMs = 10.0;
    private const double MaxYMaxMs = 60000.0;

    private readonly SampleRepository _samples;
    private readonly DiagnosticsRepository _diagnostics;
    private readonly ChartTimelineCoordinator _timeline;
    private WinUIPlot? _plotControl;
    private bool _isDarkTheme;
    private bool _disposed;
    private double? _manualYMax;
    private double _currentYMax = 100.0;

    private IReadOnlyList<PingSample> _plottedSamples = Array.Empty<PingSample>();
    private Marker? _hoverMarker;
    private Text? _hoverLabel;
    private int _hoverIndex = -1;

    public HostViewModel Host { get; }

    public bool IsDarkTheme => _isDarkTheme;

    public int PreferredExportWidth => _plotControl is { ActualWidth: > 0 }
        ? (int)Math.Clamp(Math.Round(_plotControl.ActualWidth), 960, 1400)
        : 1200;

    public int PreferredExportHeight => _plotControl is { ActualHeight: > 0 }
        ? (int)Math.Clamp(Math.Round(_plotControl.ActualHeight), 180, 600)
        : Math.Max(220, (int)Math.Round(ChartHeight));

    [ObservableProperty]
    public partial double ChartHeight { get; set; }

    [ObservableProperty]
    public partial string ViewportStatsText { get; set; }

    public HostChartViewModel(
        HostViewModel host,
        SampleRepository samples,
        DiagnosticsRepository diagnostics,
        ChartTimelineCoordinator timeline,
        double chartHeight)
    {
        Host = host;
        _samples = samples;
        _diagnostics = diagnostics;
        _timeline = timeline;
        ChartHeight = chartHeight;
        ViewportStatsText = "no samples in range";

        _timeline.TimelineChanged += OnTimelineChanged;
    }

    public void Attach(WinUIPlot plotControl)
    {
        Detach();

        _plotControl = plotControl;
        _plotControl.ActualThemeChanged += OnPlotThemeChanged;
        _plotControl.PointerReleased += OnPlotPointerReleased;
        _plotControl.PointerWheelChanged += OnPlotPointerWheelChanged;
        _plotControl.DoubleTapped += OnPlotDoubleTapped;
        _plotControl.PointerMoved += OnPlotPointerMoved;
        _plotControl.PointerExited += OnPlotPointerExited;

        SyncThemeFromControl();
        ConfigureHorizontalOnlyInteraction(_plotControl);
        ApplyChrome(_plotControl.Plot);
        RefreshPlot();
    }

    public void Detach(WinUIPlot? expectedControl = null)
    {
        if (_plotControl is null)
        {
            return;
        }

        // Ignore stale Unloaded calls from a replaced HostChartCard container after
        // ItemsControl re-realizes items during a reorder.
        if (expectedControl is not null && !ReferenceEquals(_plotControl, expectedControl))
        {
            return;
        }

        _plotControl.ActualThemeChanged -= OnPlotThemeChanged;
        _plotControl.PointerReleased -= OnPlotPointerReleased;
        _plotControl.PointerWheelChanged -= OnPlotPointerWheelChanged;
        _plotControl.DoubleTapped -= OnPlotDoubleTapped;
        _plotControl.PointerMoved -= OnPlotPointerMoved;
        _plotControl.PointerExited -= OnPlotPointerExited;
        _plotControl = null;
    }

    public byte[]? CapturePlotPng(int width, int height)
    {
        if (_plotControl is null || _disposed)
        {
            return null;
        }

        var markerWasVisible = _hoverMarker?.IsVisible ?? false;
        var labelWasVisible = _hoverLabel?.IsVisible ?? false;

        try
        {
            if (_hoverMarker is not null) _hoverMarker.IsVisible = false;
            if (_hoverLabel is not null) _hoverLabel.IsVisible = false;

            using var image = _plotControl.Plot.GetImage(width, height);
            return image.GetImageBytes(ImageFormat.Png);
        }
        finally
        {
            if (_hoverMarker is not null) _hoverMarker.IsVisible = markerWasVisible;
            if (_hoverLabel is not null) _hoverLabel.IsVisible = labelWasVisible;
        }
    }

    public void OnNewSample()
    {
        if (_disposed)
        {
            return;
        }

        if (_timeline.FollowLive)
        {
            // Coordinator advances live window and notifies all charts in lockstep.
            _timeline.AdvanceLiveIfFollowing();
            return;
        }

        RefreshPlotSafe();
    }

    private void OnTimelineChanged(object? sender, HostChartViewModel? source)
    {
        if (_disposed)
        {
            return;
        }

        RefreshPlotSafe();
    }

    private static void ConfigureHorizontalOnlyInteraction(WinUIPlot plotControl)
    {
        plotControl.Menu = null;
        plotControl.UserInputProcessor.LeftClickDragPan(enable: true, horizontal: true, vertical: false);
        plotControl.UserInputProcessor.RightClickDragZoom(enable: true, horizontal: true, vertical: false);
        // Disable unconditional wheel zoom so plain scrolling moves the parent ScrollViewer;
        // Ctrl + scroll is handled explicitly in OnPlotPointerWheelChanged.
        plotControl.UserInputProcessor.RemoveAll<MouseWheelZoom>();
    }

    private void OnPlotPointerReleased(object sender, PointerRoutedEventArgs e) =>
        PushPlotLimitsToCoordinator(exitLiveFollow: true);

    private void OnPlotPointerWheelChanged(object sender, PointerRoutedEventArgs e)
    {
        if (_plotControl is null || _disposed)
        {
            return;
        }

        var point = e.GetCurrentPoint(_plotControl);
        var delta = point.Properties.MouseWheelDelta;
        if (delta == 0)
        {
            return;
        }

        var plot = _plotControl.Plot;
        var dataRect = plot.LastRender.DataRect;
        var scale = (float)Math.Max(0.1, plot.ScaleFactor);
        var xDip = (float)(point.Position.X * _plotControl.DisplayScale) / scale;
        var yDip = (float)(point.Position.Y * _plotControl.DisplayScale) / scale;

        // Hovering over the left Y-axis gutter zooms this chart's ms scale (anchored at 0)
        // without changing Live follow or scrolling the chart stack.
        if (IsOverYAxis(dataRect, xDip, yDip))
        {
            e.Handled = true;
            var yFactor = Math.Pow(0.8, delta / 120.0);
            var baseMax = _manualYMax ?? _currentYMax;
            var newYMax = Math.Clamp(baseMax * yFactor, MinYMaxMs, MaxYMaxMs);
            _manualYMax = newYMax;
            ApplyYAxisLimits(plot, newYMax);
            _plotControl.Refresh();
            return;
        }

        if (!e.KeyModifiers.HasFlag(VirtualKeyModifiers.Control))
        {
            return;
        }

        e.Handled = true;

        var anchor = dataRect.HasArea
            ? Math.Clamp((xDip - dataRect.Left) / dataRect.Width, 0.0, 1.0)
            : 0.5;

        var factor = Math.Pow(0.8, delta / 120.0);
        var currentWidth = _timeline.ViewportWidth;
        var newSeconds = Math.Clamp(currentWidth.TotalSeconds * factor, 10.0, TimeSpan.FromDays(14).TotalSeconds);
        var newWidth = TimeSpan.FromSeconds(newSeconds);
        var anchorUtc = _timeline.ViewportStart + TimeSpan.FromTicks((long)(currentWidth.Ticks * anchor));
        var newStart = anchorUtc - TimeSpan.FromTicks((long)(newWidth.Ticks * anchor));

        _timeline.SyncFromChart(this, newStart, newWidth, exitLiveFollow: true);
    }

    private void OnPlotDoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
    {
        if (_plotControl is null || _disposed || _manualYMax is null)
        {
            return;
        }

        var plot = _plotControl.Plot;
        var dataRect = plot.LastRender.DataRect;
        var pos = e.GetPosition(_plotControl);
        var scale = (float)Math.Max(0.1, plot.ScaleFactor);
        var xDip = (float)(pos.X * _plotControl.DisplayScale) / scale;
        var yDip = (float)(pos.Y * _plotControl.DisplayScale) / scale;

        if (!IsOverYAxis(dataRect, xDip, yDip))
        {
            return;
        }

        e.Handled = true;
        _manualYMax = null;
        RefreshPlotSafe();
    }

    private static bool IsOverYAxis(PixelRect dataRect, float xDip, float yDip) =>
        dataRect.HasArea && xDip >= 0f && xDip < dataRect.Left && yDip >= dataRect.Top && yDip <= dataRect.Bottom;

    private void ApplyYAxisLimits(Plot plot, double max)
    {
        _currentYMax = max;
        plot.Axes.SetLimitsY(0, max);
        plot.Axes.Rules.Clear();
        plot.Axes.Rules.Add(new ScottPlot.AxisRules.LockedVertical(plot.Axes.Left, 0, max));
    }

    private void PushPlotLimitsToCoordinator(bool exitLiveFollow)
    {
        if (_plotControl is null)
        {
            return;
        }

        var limits = _plotControl.Plot.Axes.GetLimits();
        if (double.IsNaN(limits.Left) || double.IsNaN(limits.Right) || limits.Right <= limits.Left)
        {
            return;
        }

        try
        {
            var startUtc = DateTime.SpecifyKind(DateTime.FromOADate(limits.Left), DateTimeKind.Utc);
            var endUtc = DateTime.SpecifyKind(DateTime.FromOADate(limits.Right), DateTimeKind.Utc);
            _timeline.SyncFromChart(
                this,
                new DateTimeOffset(startUtc, TimeSpan.Zero),
                endUtc - startUtc,
                exitLiveFollow);
        }
        catch
        {
            // Ignore out-of-range OADate gestures.
        }
    }

    private void OnPlotThemeChanged(FrameworkElement sender, object args)
    {
        SyncThemeFromControl();
        RefreshPlotSafe();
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

    public void RefreshPlotSafe()
    {
        try
        {
            RefreshPlot();
        }
        catch
        {
            // Never let chart rendering issues take down the app.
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

        var start = _timeline.ViewportStart;
        var end = _timeline.ViewportEnd;
        var raw = _samples.GetInRange(Host.IdString, start, end);
        UpdateViewportStats(raw);

        var intervalSec = Math.Max(1, Host.Config.IntervalSeconds);
        var halfSampleDays = TimeSpan.FromSeconds(intervalSec * 0.5).TotalDays;
        var noDataGapDays = TimeSpan.FromSeconds(Math.Max(12, intervalSec * 2.4)).TotalDays;

        // For 24h/7d viewports, decimate for crisp rendering while preserving spikes, failures, and gaps.
        var data = raw.Count > DownsampleThreshold
            ? DownsamplePreservingExtremes(raw, noDataGapDays)
            : raw;

        _plottedSamples = data;
        _hoverIndex = -1;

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
                ys.Add(double.NaN);
            }
        }

        // For downsampled multi-day series, widen effective gap check to avoid false no-data bands between buckets.
        var effectiveGapDays = raw.Count > DownsampleThreshold
            ? Math.Max(noDataGapDays, (end - start).TotalDays / DownsampleBuckets * 2.5)
            : noDataGapDays;

        AddNoDataRegions(plot, xs, effectiveGapDays);
        AddOutageRegions(plot, xs, failed, effectiveGapDays, halfSampleDays);

        if (Host.Config.ShowWarningThresholdLine && Host.Config.WarningThresholdMs > 0)
        {
            var thresholdLine = plot.Add.HorizontalLine(Host.Config.WarningThresholdMs);
            thresholdLine.Color = _isDarkTheme ? ThresholdLineDark : ThresholdLineLight;
            thresholdLine.LineWidth = 1.0f;
            thresholdLine.LinePattern = LinePattern.Dashed;
        }

        AddRttSeries(plot, xs, ys, effectiveGapDays);

        // Draw high-latency warning markers (cap at 250 on 7d views so markers never overwhelm the plot).
        var diagEvents = _diagnostics.GetInRange(Host.IdString, start, end);
        var warningMarkers = 0;
        foreach (var evt in diagEvents)
        {
            if (evt.Kind != DiagnosticKind.HighLatency)
            {
                continue;
            }

            if (++warningMarkers > 250)
            {
                break;
            }

            var marker = plot.Add.VerticalLine(evt.Timestamp.UtcDateTime.ToOADate());
            marker.Color = WarningLine;
            marker.LineWidth = 1.25f;
            marker.LinePattern = LinePattern.DenselyDashed;
        }

        plot.Axes.Bottom.TickGenerator = new LocalTimeFromUtcTickGenerator();
        plot.Axes.SetLimitsX(start.UtcDateTime.ToOADate(), end.UtcDateTime.ToOADate());

        var defaultMax = Host.Config.WarningThresholdMs > 0
            ? Math.Clamp((double)Host.Config.WarningThresholdMs, MinYMaxMs, MaxYMaxMs)
            : 100.0;
        ApplyYAxisLimits(plot, _manualYMax ?? defaultMax);

        EnsureHoverOverlays(plot);
        _plotControl.Refresh();
    }

    private void UpdateViewportStats(IReadOnlyList<PingSample> raw)
    {
        if (raw.Count == 0)
        {
            ViewportStatsText = "no samples in range";
            return;
        }

        long min = long.MaxValue;
        long max = long.MinValue;
        long sum = 0;
        var okCount = 0;
        var lossCount = 0;

        foreach (var s in raw)
        {
            if (s.Success && s.RttMs is long rtt && rtt >= 0)
            {
                if (rtt < min) min = rtt;
                if (rtt > max) max = rtt;
                sum += rtt;
                okCount++;
            }
            else
            {
                lossCount++;
            }
        }

        if (okCount == 0)
        {
            ViewportStatsText = $"100% loss ({lossCount} failed)";
            return;
        }

        var avg = (long)Math.Round(sum / (double)okCount);
        var lossPct = lossCount > 0
            ? $" · {lossCount * 100.0 / raw.Count:0.#}% loss"
            : string.Empty;
        ViewportStatsText = $"min {min} · avg {avg} · max {max} ms{lossPct}";
    }

    /// <summary>
    /// Bucket downsampling preserving min/max RTT spikes, outages, and stop/start gaps.
    /// </summary>
    private static IReadOnlyList<PingSample> DownsamplePreservingExtremes(
        IReadOnlyList<PingSample> raw,
        double noDataGapDays)
    {
        var result = new List<PingSample>(DownsampleBuckets * 2);
        var bucketSize = Math.Max(2, raw.Count / DownsampleBuckets);

        for (var i = 0; i < raw.Count; i += bucketSize)
        {
            var end = Math.Min(raw.Count, i + bucketSize);
            PingSample? minSample = null;
            PingSample? maxSample = null;
            PingSample? failSample = null;
            var minIdx = -1;
            var maxIdx = -1;
            var failIdx = -1;

            for (var j = i; j < end; j++)
            {
                var s = raw[j];
                if (!s.Success)
                {
                    if (failSample is null)
                    {
                        failSample = s;
                        failIdx = j;
                    }
                }
                else if (s.RttMs is long rtt)
                {
                    if (minSample is null || rtt < (minSample.RttMs ?? long.MaxValue))
                    {
                        minSample = s;
                        minIdx = j;
                    }

                    if (maxSample is null || rtt > (maxSample.RttMs ?? long.MinValue))
                    {
                        maxSample = s;
                        maxIdx = j;
                    }
                }
            }

            // Emit chosen representatives in original chronological order.
            var picks = new List<(int Idx, PingSample Sample)>(3);
            if (minSample is not null) picks.Add((minIdx, minSample));
            if (maxSample is not null && maxIdx != minIdx) picks.Add((maxIdx, maxSample));
            if (failSample is not null) picks.Add((failIdx, failSample));
            picks.Sort((a, b) => a.Idx.CompareTo(b.Idx));

            foreach (var pick in picks)
            {
                result.Add(pick.Sample);
            }
        }

        _ = noDataGapDays;
        return result;
    }

    private void EnsureHoverOverlays(Plot plot)
    {
        var hair = _isDarkTheme ? Color.FromHex("#D0D0D0") : Color.FromHex("#5C5C5C");

        _hoverMarker = plot.Add.Marker(0, 0);
        _hoverMarker.IsVisible = false;
        _hoverMarker.Size = 12;
        _hoverMarker.Shape = MarkerShape.OpenCircle;
        _hoverMarker.Color = SeriesGreen;
        _hoverMarker.LineWidth = 2;

        _hoverLabel = plot.Add.Text(string.Empty, 0, 0);
        _hoverLabel.IsVisible = false;
        _hoverLabel.LabelFontColor = hair;
        _hoverLabel.LabelBold = true;
        _hoverLabel.LabelFontSize = 11;
        _hoverLabel.LabelBackgroundColor = _isDarkTheme
            ? Color.FromHex("#2C2C2C").WithAlpha(0.92)
            : Color.FromHex("#FFFFFF").WithAlpha(0.92);
        _hoverLabel.LabelBorderColor = hair;
        _hoverLabel.LabelBorderWidth = 1;
        _hoverLabel.LabelPadding = HoverLabelPadding;
        _hoverLabel.OffsetX = 10;
        _hoverLabel.OffsetY = -10;
        _hoverLabel.LabelAlignment = Alignment.LowerLeft;
    }

    private void OnPlotPointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (_plotControl is null || _plottedSamples.Count == 0)
        {
            return;
        }

        var pos = e.GetCurrentPoint(_plotControl).Position;
        var scale = _plotControl.DisplayScale;
        var mousePixel = new Pixel((float)(pos.X * scale), (float)(pos.Y * scale));

        if (!TryFindNearestPoint(mousePixel, out var index, out var sample))
        {
            HideHover();
            return;
        }

        if (index == _hoverIndex)
        {
            return;
        }

        _hoverIndex = index;
        ShowHover(sample);
    }

    private void OnPlotPointerExited(object sender, PointerRoutedEventArgs e) => HideHover();

    private bool TryFindNearestPoint(Pixel mousePixel, out int index, out PingSample sample)
    {
        index = -1;
        sample = null!;
        if (_plotControl is null || _plottedSamples.Count == 0)
        {
            return false;
        }

        var plot = _plotControl.Plot;
        var dataRect = plot.LastRender.DataRect;
        var scale = (float)Math.Max(0.1, plot.ScaleFactor);
        var minX = dataRect.HasArea ? dataRect.Left * scale : float.NegativeInfinity;
        var maxX = dataRect.HasArea ? dataRect.Right * scale : float.PositiveInfinity;
        var minY = dataRect.HasArea ? dataRect.Top * scale - 1f : float.NegativeInfinity;
        var maxY = dataRect.HasArea ? dataRect.Bottom * scale + 1f : float.PositiveInfinity;
        var bestIndex = -1;
        var bestDistSq = double.MaxValue;
        var maxDistSq = HoverSnapPixels * HoverSnapPixels;

        for (var i = 0; i < _plottedSamples.Count; i++)
        {
            var candidate = _plottedSamples[i];
            var x = candidate.TimestampUtc.UtcDateTime.ToOADate();
            var y = candidate.Success && candidate.RttMs is long rtt && rtt >= 0 ? rtt : 0;
            var pixel = plot.GetPixel(new Coordinates(x, y));
            if (pixel.X < minX || pixel.X > maxX || pixel.Y < minY || pixel.Y > maxY)
            {
                continue;
            }
            var dx = pixel.X - mousePixel.X;
            var dy = pixel.Y - mousePixel.Y;
            var distSq = dx * dx + dy * dy;
            if (distSq < bestDistSq)
            {
                bestDistSq = distSq;
                bestIndex = i;
            }
        }

        if (bestIndex < 0 || bestDistSq > maxDistSq)
        {
            return false;
        }

        index = bestIndex;
        sample = _plottedSamples[bestIndex];
        return true;
    }

    private void ShowHover(PingSample sample)
    {
        if (_plotControl is null || _hoverMarker is null || _hoverLabel is null)
        {
            return;
        }

        var x = sample.TimestampUtc.UtcDateTime.ToOADate();
        var local = sample.TimestampUtc.ToLocalTime();
        double y;
        string valueText;
        Color accent;

        if (sample.Success && sample.RttMs is long rtt && rtt >= 0)
        {
            y = rtt;
            valueText = $"{rtt} ms";
            accent = SeriesGreen;
        }
        else
        {
            y = 0;
            valueText = "timeout";
            accent = OutageEdge;
        }

        var at = new Coordinates(x, y);
        _hoverMarker.Location = at;
        _hoverMarker.Color = accent;
        _hoverMarker.IsVisible = true;

        var labelText = $"{local:yyyy-MM-dd h:mm:ss tt}  ·  {valueText}";
        _hoverLabel.Location = at;
        _hoverLabel.LabelText = labelText;
        _hoverLabel.LabelFontColor = accent;
        _hoverLabel.LabelBorderColor = accent;
        PositionHoverLabel(_plotControl.Plot, _hoverLabel, at, labelText);
        _hoverLabel.IsVisible = true;

        _plotControl.Refresh();
    }

    private static void PositionHoverLabel(Plot plot, Text label, Coordinates at, string text)
    {
        var dataRect = plot.LastRender.DataRect;
        if (!dataRect.HasArea)
        {
            label.LabelAlignment = Alignment.LowerLeft;
            label.OffsetX = 10;
            label.OffsetY = -10;
            return;
        }

        // LastRender.DataRect, OffsetX/Y, and LabelStyle.Measure are in unscaled DIP units,
        // while Plot.GetPixel returns scaled screen pixels.
        var scale = (float)Math.Max(0.1, plot.ScaleFactor);
        var dot = plot.GetPixel(at).Divide(scale);

        PixelSize textSize;
        using (var paint = Paint.NewDisposablePaint())
        {
            textSize = label.LabelStyle.Measure(text, paint).Size;
        }

        var halfPad = HoverLabelPadding + label.LabelBorderWidth;
        var boxW = textSize.Width + (halfPad * 2f);
        var boxH = textSize.Height + (halfPad * 2f);

        const float gap = 10f;
        const float edgePad = 6f;

        // Prefer right of dot; flip left when near the right edge.
        var left = dot.X + gap + boxW <= dataRect.Right - edgePad
            ? dot.X + gap
            : dot.X - gap - boxW;

        // Prefer above dot; flip below when near the top edge.
        var top = dot.Y - gap - boxH >= dataRect.Top + edgePad
            ? dot.Y - gap - boxH
            : dot.Y + gap;

        // Clamp inside the data area so narrow/short charts never clip the tooltip.
        var maxLeft = Math.Max(dataRect.Left + edgePad, dataRect.Right - edgePad - boxW);
        var maxTop = Math.Max(dataRect.Top + edgePad, dataRect.Bottom - edgePad - boxH);
        left = Math.Clamp(left, dataRect.Left + edgePad, maxLeft);
        top = Math.Clamp(top, dataRect.Top + edgePad, maxTop);

        label.LabelAlignment = Alignment.UpperLeft;
        label.OffsetX = (left + halfPad) - dot.X;
        label.OffsetY = (top + halfPad) - dot.Y;
    }

    private void HideHover()
    {
        if (_hoverIndex < 0)
        {
            return;
        }

        _hoverIndex = -1;
        if (_hoverMarker is not null) _hoverMarker.IsVisible = false;
        if (_hoverLabel is not null) _hoverLabel.IsVisible = false;
        _plotControl?.Refresh();
    }

    private static void AddNoDataRegions(Plot plot, IReadOnlyList<double> xs, double noDataGapDays)
    {
        for (var i = 1; i < xs.Count; i++)
        {
            if (xs[i] - xs[i - 1] <= noDataGapDays)
            {
                continue;
            }

            var span = plot.Add.HorizontalSpan(xs[i - 1], xs[i]);
            span.FillColor = NoDataFill;
            span.LineWidth = 0;
        }
    }

    private static void AddOutageRegions(
        Plot plot,
        IReadOnlyList<double> xs,
        IReadOnlyList<bool> failed,
        double noDataGapDays,
        double halfSampleDays)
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
            i++;
            while (i < failed.Count && failed[i] && xs[i] - xs[i - 1] <= noDataGapDays)
            {
                i++;
            }

            var end = i - 1;
            var x1 = xs[start] - halfSampleDays;
            var x2 = xs[end] + halfSampleDays;
            if (x2 <= x1) x2 = x1 + halfSampleDays;

            var span = plot.Add.HorizontalSpan(x1, x2);
            span.FillColor = OutageFill;
            span.LineColor = OutageEdge;
            span.LineWidth = 1;
            span.LinePattern = LinePattern.DenselyDashed;
        }
    }

    private static void AddRttSeries(
        Plot plot,
        IReadOnlyList<double> xs,
        IReadOnlyList<double> ys,
        double noDataGapDays)
    {
        var i = 0;
        while (i < ys.Count)
        {
            while (i < ys.Count && double.IsNaN(ys[i])) i++;
            if (i >= ys.Count) break;

            var start = i;
            i++;
            while (i < ys.Count && !double.IsNaN(ys[i]) && xs[i] - xs[i - 1] <= noDataGapDays)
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
        }
    }

    private void ApplyChrome(Plot plot)
    {
        if (_isDarkTheme)
        {
            plot.FigureBackground.Color = Color.FromHex("#2C2C2C");
            plot.DataBackground.Color = Color.FromHex("#2C2C2C");
            plot.Axes.Color(Color.FromHex("#9A9A9A"));
            plot.Grid.MajorLineColor = Color.FromHex("#3F3F3F");
        }
        else
        {
            plot.FigureBackground.Color = Color.FromHex("#FFFFFF");
            plot.DataBackground.Color = Color.FromHex("#FFFFFF");
            plot.Axes.Color(Color.FromHex("#5C5C5C"));
            plot.Grid.MajorLineColor = Color.FromHex("#E8E8E8");
        }

        plot.Grid.MinorLineColor = Colors.Transparent;
        plot.Axes.Bottom.Label.Text = string.Empty;
        plot.Axes.Left.Label.Text = "ms";
        plot.Axes.Left.Label.FontSize = 10;
        plot.Axes.Bottom.TickLabelStyle.FontSize = 10;
        plot.Axes.Left.TickLabelStyle.FontSize = 10;
        plot.Axes.FrameWidth(1);
        plot.Axes.FrameColor(plot.Grid.MajorLineColor);
        plot.Legend.IsVisible = false;
        plot.Title(string.Empty);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _timeline.TimelineChanged -= OnTimelineChanged;
        Detach();
    }

    /// <summary>
    /// Keeps plot X-coordinates in UTC OADates while placing and formatting bottom-axis ticks in local time.
    /// </summary>
    private sealed class LocalTimeFromUtcTickGenerator : ITickGenerator
    {
        private const double MinOaDate = -657434.0;
        private const double MaxOaDate = 2958465.0;
        private readonly ScottPlot.TickGenerators.DateTimeAutomatic _inner = new();

        public Tick[] Ticks { get; private set; } = Array.Empty<Tick>();

        public int MaxTickCount
        {
            get => _inner.MaxTickCount;
            set => _inner.MaxTickCount = value;
        }

        public void Regenerate(
            CoordinateRange range,
            Edge edge,
            PixelLength axisLength,
            Paint paint,
            LabelStyle labelStyle)
        {
            if (double.IsNaN(range.Min) || double.IsNaN(range.Max)
                || range.Min <= MinOaDate || range.Max >= MaxOaDate
                || range.Max <= range.Min)
            {
                Ticks = Array.Empty<Tick>();
                return;
            }

            var minUtc = DateTime.SpecifyKind(DateTime.FromOADate(range.Min), DateTimeKind.Utc);
            var maxUtc = DateTime.SpecifyKind(DateTime.FromOADate(range.Max), DateTimeKind.Utc);
            var minLocal = minUtc.ToLocalTime();
            var maxLocal = maxUtc.ToLocalTime();

            var useFixedOffset = maxLocal <= minLocal;
            var fixedOffset = useFixedOffset ? TimeZoneInfo.Local.GetUtcOffset(minUtc) : TimeSpan.Zero;
            var localRange = useFixedOffset
                ? new CoordinateRange((minUtc + fixedOffset).ToOADate(), (maxUtc + fixedOffset).ToOADate())
                : new CoordinateRange(minLocal.ToOADate(), maxLocal.ToOADate());

            _inner.Regenerate(localRange, edge, axisLength, paint, labelStyle);

            var innerTicks = _inner.Ticks;
            var mapped = new Tick[innerTicks.Length];
            for (var i = 0; i < innerTicks.Length; i++)
            {
                var t = innerTicks[i];
                var localDt = DateTime.FromOADate(t.Position);
                var utcPos = useFixedOffset
                    ? (localDt - fixedOffset).ToOADate()
                    : DateTime.SpecifyKind(localDt, DateTimeKind.Local).ToUniversalTime().ToOADate();
                mapped[i] = new Tick(utcPos, t.Label, t.IsMajor);
            }

            Ticks = mapped;
        }
    }
}
