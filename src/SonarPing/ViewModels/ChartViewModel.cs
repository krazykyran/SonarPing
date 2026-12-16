using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Input;
using ScottPlot;
using ScottPlot.Plottables;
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

    /// <summary>
    /// When true, new samples keep the right edge pinned to now.
    /// Only the Live button turns this on; pan / jump-to-event turn it off.
    /// </summary>
    private bool _followLive;

    private IReadOnlyList<PingSample> _viewportSamples = Array.Empty<PingSample>();
    private Marker? _hoverMarker;
    private Text? _hoverLabel;
    private int _hoverIndex = -1;

    /// <summary>Max cursor distance (px) to snap onto a point.</summary>
    private const float HoverSnapPixels = 28;

    [ObservableProperty]
    private DateTimeOffset _viewportStart = DateTimeOffset.UtcNow - TimeSpan.FromMinutes(10);

    [ObservableProperty]
    private TimeSpan _viewportWidth = TimeSpan.FromMinutes(10);

    [ObservableProperty]
    private string _viewportStartLabel = string.Empty;

    [ObservableProperty]
    private string _viewportEndLabel = string.Empty;

    [ObservableProperty]
    private string _selectedZoom = "10m";

    public DateTimeOffset ViewportEnd => ViewportStart + ViewportWidth;

    public bool IsZoom10m => SelectedZoom == "10m";
    public bool IsZoom1h => SelectedZoom == "1h";
    public bool IsZoom4h => SelectedZoom == "4h";

    partial void OnSelectedZoomChanged(string value)
    {
        OnPropertyChanged(nameof(IsZoom10m));
        OnPropertyChanged(nameof(IsZoom1h));
        OnPropertyChanged(nameof(IsZoom4h));
    }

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
            _plotControl.PointerReleased -= OnPlotPointerReleased;
            _plotControl.PointerWheelChanged -= OnPlotPointerWheelChanged;
            _plotControl.PointerMoved -= OnPlotPointerMoved;
            _plotControl.PointerExited -= OnPlotPointerExited;
        }

        _plotControl = plotControl;
        _plotControl.ActualThemeChanged += OnPlotThemeChanged;
        _plotControl.PointerReleased += OnPlotPointerReleased;
        _plotControl.PointerWheelChanged += OnPlotPointerWheelChanged;
        _plotControl.PointerMoved += OnPlotPointerMoved;
        _plotControl.PointerExited += OnPlotPointerExited;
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

    private void OnPlotPointerReleased(object sender, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e) =>
        SyncViewportFromPlot(exitLiveFollow: true);

    private void OnPlotPointerWheelChanged(object sender, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e)
    {
        // ScottPlot applies wheel zoom first; adopt limits on the next dispatcher tick.
        _plotControl?.DispatcherQueue.TryEnqueue(() => SyncViewportFromPlot(exitLiveFollow: true));
    }

    /// <summary>
    /// Copy ScottPlot's current X window into our viewport and optionally leave live-follow
    /// (mouse pan / wheel / right-drag zoom must not keep yanking to now).
    /// </summary>
    private void SyncViewportFromPlot(bool exitLiveFollow)
    {
        if (_plotControl is null)
        {
            return;
        }

        var limits = _plotControl.Plot.Axes.GetLimits();
        var startUtc = DateTime.SpecifyKind(DateTime.FromOADate(limits.Left), DateTimeKind.Utc);
        var endUtc = DateTime.SpecifyKind(DateTime.FromOADate(limits.Right), DateTimeKind.Utc);
        var newStart = new DateTimeOffset(startUtc, TimeSpan.Zero);
        var newWidth = endUtc - startUtc;
        if (newWidth <= TimeSpan.Zero)
        {
            return;
        }

        var startDelta = Math.Abs((newStart - ViewportStart).TotalSeconds);
        var widthDelta = Math.Abs((newWidth - ViewportWidth).TotalSeconds);
        if (startDelta < 0.5 && widthDelta < 0.5)
        {
            return;
        }

        if (exitLiveFollow)
        {
            _followLive = false;
        }

        ViewportStart = newStart;
        ViewportWidth = newWidth;
        UpdateLabel();
        // Reload samples for the new window immediately (don't wait for the next ping).
        RefreshPlot();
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

    public void FollowLiveEdge()
    {
        _followLive = true;
        SetViewport(DateTimeOffset.UtcNow - ViewportWidth);
    }

    public void CenterOn(DateTimeOffset instantUtc)
    {
        _followLive = false;
        SetViewport(instantUtc - TimeSpan.FromTicks(ViewportWidth.Ticks / 2));
    }

    public void OnSample(PingSample sample)
    {
        try
        {
            if (_followLive)
            {
                SetViewport(DateTimeOffset.UtcNow - ViewportWidth);
                return;
            }

            // Keep the current (possibly historical) window painted; don't wait for
            // the new point to fall inside the viewport before redrawing.
            RefreshPlot();
        }
        catch
        {
            // Never let chart rendering issues take down the app.
        }
    }

    public void SetViewport(DateTimeOffset startUtc)
    {
        ViewportStart = startUtc;
        UpdateLabel();
        try
        {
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
        _viewportSamples = data;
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

        plot.Axes.Bottom.TickGenerator = new LocalTimeFromUtcTickGenerator();
        plot.Axes.SetLimitsX(ViewportStart.UtcDateTime.ToOADate(), ViewportEnd.UtcDateTime.ToOADate());

        var finite = ys.Where(v => !double.IsNaN(v)).ToArray();
        var max = finite.Length == 0 ? 100 : Math.Max(10, finite.Max() * 1.15);
        plot.Axes.SetLimitsY(0, max);

        // Re-lock Y after fitting so wheel / residual gestures can't drift the RTT scale.
        plot.Axes.Rules.Clear();
        plot.Axes.Rules.Add(new ScottPlot.AxisRules.LockedVertical(plot.Axes.Left, 0, max));

        EnsureHoverOverlays(plot, max);
        _plotControl.Refresh();
    }

    private void EnsureHoverOverlays(Plot plot, double yMax)
    {
        var hair = _isDarkTheme ? Color.FromHex("#D0D0D0") : Color.FromHex("#5C5C5C");

        _hoverMarker = plot.Add.Marker(0, 0);
        _hoverMarker.IsVisible = false;
        _hoverMarker.Size = 14;
        _hoverMarker.Shape = MarkerShape.OpenCircle;
        _hoverMarker.Color = SeriesGreen;
        _hoverMarker.LineWidth = 2;

        _hoverLabel = plot.Add.Text(string.Empty, 0, 0);
        _hoverLabel.IsVisible = false;
        _hoverLabel.LabelFontColor = hair;
        _hoverLabel.LabelBold = true;
        _hoverLabel.LabelFontSize = 12;
        _hoverLabel.LabelBackgroundColor = _isDarkTheme
            ? Color.FromHex("#2C2C2C").WithAlpha(0.92)
            : Color.FromHex("#FFFFFF").WithAlpha(0.92);
        _hoverLabel.LabelBorderColor = hair;
        _hoverLabel.LabelBorderWidth = 1;
        _hoverLabel.LabelPadding = 4;
        _hoverLabel.OffsetX = 10;
        _hoverLabel.OffsetY = -10;
        _hoverLabel.LabelAlignment = Alignment.LowerLeft;

        _ = yMax;
    }

    private void OnPlotPointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (_plotControl is null || _viewportSamples.Count == 0)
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

    /// <summary>Nearest sample by screen distance (X+Y), not time-only.</summary>
    private bool TryFindNearestPoint(Pixel mousePixel, out int index, out PingSample sample)
    {
        index = -1;
        sample = null!;
        if (_plotControl is null || _viewportSamples.Count == 0)
        {
            return false;
        }

        var plot = _plotControl.Plot;
        var bestIndex = -1;
        var bestDistSq = double.MaxValue;
        var maxDistSq = HoverSnapPixels * HoverSnapPixels;

        for (var i = 0; i < _viewportSamples.Count; i++)
        {
            var candidate = _viewportSamples[i];
            var x = candidate.TimestampUtc.UtcDateTime.ToOADate();
            var y = candidate.Success && candidate.RttMs is long rtt && rtt >= 0 ? rtt : 0;
            var pixel = plot.GetPixel(new Coordinates(x, y));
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
        sample = _viewportSamples[bestIndex];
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

        _hoverLabel.Location = at;
        _hoverLabel.LabelText = $"{local:yyyy-MM-dd h:mm:ss tt}  ·  {valueText}";
        _hoverLabel.LabelFontColor = accent;
        _hoverLabel.LabelBorderColor = accent;
        _hoverLabel.IsVisible = true;

        _plotControl.Refresh();
    }

    private void HideHover()
    {
        if (_hoverIndex < 0)
        {
            return;
        }

        _hoverIndex = -1;
        if (_hoverMarker is not null)
        {
            _hoverMarker.IsVisible = false;
        }

        if (_hoverLabel is not null)
        {
            _hoverLabel.IsVisible = false;
        }

        _plotControl?.Refresh();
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

            // Grow a failure run only across tight gaps. A >12s hole is stop/start
            // (no-data), not packet loss — split there instead of dropping long outages.
            var start = i;
            i++;
            while (i < failed.Count && failed[i] && xs[i] - xs[i - 1] <= NoDataGapDays)
            {
                i++;
            }

            var end = i - 1;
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
        ViewportStartLabel = localStart.ToString("yyyy-MM-dd h:mm:ss tt");
        ViewportEndLabel = localEnd.ToString("yyyy-MM-dd h:mm:ss tt");
    }

    [RelayCommand]
    private void GoLive() => FollowLiveEdge();

    /// <summary>Shift the window one full viewport earlier (pan left).</summary>
    [RelayCommand]
    private void PanLeft()
    {
        _followLive = false;
        SetViewport(ViewportStart - ViewportWidth);
    }

    /// <summary>Shift the window one full viewport later (pan right), clamped to now.</summary>
    [RelayCommand]
    private void PanRight()
    {
        _followLive = false;
        var next = ViewportStart + ViewportWidth;
        var liveStart = DateTimeOffset.UtcNow - ViewportWidth;
        if (next > liveStart)
        {
            next = liveStart;
        }

        SetViewport(next);
    }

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

        if (_followLive)
        {
            SetViewport(DateTimeOffset.UtcNow - ViewportWidth);
            return;
        }

        // Keep the right edge anchored so zooming feels like a time-window change.
        SetViewport(end - width);
    }

    /// <summary>
    /// Keeps plot X-coordinates in UTC OADates while placing and formatting bottom-axis ticks in local time.
    /// Delegating to <see cref="ScottPlot.TickGenerators.DateTimeAutomatic"/> in local space keeps tick
    /// boundaries aligned to local clock marks (including half-hour timezones like UTC+10:30) and preserves
    /// ScottPlot's adaptive time/date formatting.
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

            // Across a DST fall-back fold on a short window, local endpoints can invert;
            // fall back to a constant offset from range start so tick spacing stays valid.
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
