using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LiveChartsCore;
using LiveChartsCore.Defaults;
using LiveChartsCore.Kernel.Sketches;
using LiveChartsCore.SkiaSharpView;
using LiveChartsCore.SkiaSharpView.Painting;
using SkiaSharp;
using SonarPing.Data;
using SonarPing.Models;

namespace SonarPing.ViewModels;

public partial class ChartViewModel : ObservableObject
{
    public static readonly TimeSpan ViewportWidth = TimeSpan.FromMinutes(10);

    private readonly SampleRepository _samples;
    private readonly EventRepository _events;
    private readonly ObservableCollection<DateTimePoint> _points = new();
    private readonly Axis _xAxis;
    private readonly Axis _yAxis;

    [ObservableProperty]
    private DateTimeOffset _viewportStart = DateTimeOffset.UtcNow - ViewportWidth;

    [ObservableProperty]
    private string _viewportLabel = string.Empty;

    [ObservableProperty]
    private DateTimeOffset _warpDate = DateTimeOffset.Now;

    [ObservableProperty]
    private TimeSpan _warpTime = DateTimeOffset.Now.TimeOfDay;

    public ISeries[] Series { get; }

    public ICartesianAxis[] XAxes { get; }

    public ICartesianAxis[] YAxes { get; }

    public DateTimeOffset ViewportEnd => ViewportStart + ViewportWidth;

    public ChartViewModel(SampleRepository samples, EventRepository events)
    {
        _samples = samples;
        _events = events;

        Series =
        [
            new LineSeries<DateTimePoint>
            {
                Values = _points,
                Name = "RTT (ms)",
                GeometrySize = 4,
                LineSmoothness = 0,
                Fill = null,
                // Null/gap points have historically crashed Skia geometry paths — we omit failures instead.
                AnimationsSpeed = TimeSpan.Zero,
                Stroke = new SolidColorPaint(SKColor.Parse("#0078D4"), 2),
                GeometryStroke = new SolidColorPaint(SKColor.Parse("#0078D4"), 2),
                GeometryFill = new SolidColorPaint(SKColor.Parse("#0078D4")),
            }
        ];

        _xAxis = new Axis
        {
            Labeler = value =>
            {
                try
                {
                    return new DateTime((long)value, DateTimeKind.Utc).ToLocalTime().ToString("HH:mm:ss");
                }
                catch
                {
                    return string.Empty;
                }
            },
            UnitWidth = TimeSpan.FromSeconds(30).Ticks,
            MinStep = TimeSpan.FromSeconds(30).Ticks,
            AnimationsSpeed = TimeSpan.Zero,
        };
        _yAxis = new Axis
        {
            Name = "ms",
            MinLimit = 0,
            MaxLimit = 100,
            AnimationsSpeed = TimeSpan.Zero,
        };

        XAxes = new ICartesianAxis[] { _xAxis };
        YAxes = new ICartesianAxis[] { _yAxis };

        FollowLiveEdge();
    }

    public void FollowLiveEdge()
    {
        SetViewport(DateTimeOffset.UtcNow - ViewportWidth);
    }

    public void OnSample(PingSample sample)
    {
        try
        {
            var liveEdge = DateTimeOffset.UtcNow - ViewportWidth;
            // Stay pinned to live edge when viewport is near now (±15s)
            if (Math.Abs((ViewportStart - liveEdge).TotalSeconds) < 15)
            {
                ViewportStart = liveEdge;
                UpdateAxes();
                UpdateLabel();
                TrimPointsBefore(ViewportStart);
                TryAppendPoint(sample);
                AutoscaleY();
            }
            else if (sample.TimestampUtc >= ViewportStart && sample.TimestampUtc <= ViewportEnd)
            {
                RefreshSeries();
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
            RefreshSeries();
            UpdateAxes();
            UpdateLabel();
        }
        catch
        {
            // Ignore chart rebuild failures.
        }
    }

    public void CenterOn(DateTimeOffset instantUtc)
    {
        SetViewport(instantUtc - TimeSpan.FromTicks(ViewportWidth.Ticks / 2));
    }

    private void RefreshSeries()
    {
        var data = _samples.GetInRange(ViewportStart, ViewportEnd);
        _points.Clear();
        foreach (var sample in data)
        {
            TryAppendPoint(sample);
        }

        AutoscaleY();
    }

    private void TryAppendPoint(PingSample sample)
    {
        // Only plot finite, successful RTTs. Failed/timeout samples are omitted so
        // LiveCharts never receives null/NaN geometry data (known crash source).
        if (!sample.Success || sample.RttMs is not long rtt || rtt < 0)
        {
            return;
        }

        var utc = DateTime.SpecifyKind(sample.TimestampUtc.UtcDateTime, DateTimeKind.Utc);
        _points.Add(new DateTimePoint(utc, rtt));
    }

    private void TrimPointsBefore(DateTimeOffset cutoff)
    {
        var cutoffUtc = cutoff.UtcDateTime;
        while (_points.Count > 0 && _points[0].DateTime < cutoffUtc)
        {
            _points.RemoveAt(0);
        }
    }

    private void AutoscaleY()
    {
        double max = 0;
        foreach (var point in _points)
        {
            if (point.Value is double value && double.IsFinite(value) && value > max)
            {
                max = value;
            }
        }

        _yAxis.MinLimit = 0;
        _yAxis.MaxLimit = max <= 0 ? 100 : Math.Max(10, max * 1.15);
    }

    private void UpdateAxes()
    {
        _xAxis.MinLimit = ViewportStart.UtcDateTime.Ticks;
        _xAxis.MaxLimit = ViewportEnd.UtcDateTime.Ticks;
    }

    private void UpdateLabel()
    {
        var localStart = ViewportStart.ToLocalTime();
        var localEnd = ViewportEnd.ToLocalTime();
        ViewportLabel = $"{localStart:yyyy-MM-dd HH:mm:ss} → {localEnd:HH:mm:ss}";
    }

    [RelayCommand]
    private void Warp(string offset)
    {
        if (!TryParseOffset(offset, out var delta))
        {
            return;
        }

        SetViewport(ViewportStart + delta);
    }

    [RelayCommand]
    private void JumpEvent(string args)
    {
        var parts = args.Split(':');
        if (parts.Length != 2)
        {
            return;
        }

        if (!Enum.TryParse<EventSeverity>(parts[0], out var severity))
        {
            return;
        }

        var anchor = ViewportStart + TimeSpan.FromTicks(ViewportWidth.Ticks / 2);
        PingEvent? evt = parts[1] switch
        {
            "prev" => _events.FindPrevious(severity, anchor),
            "next" => _events.FindNext(severity, anchor),
            _ => null
        };

        if (evt is not null)
        {
            CenterOn(evt.TimestampUtc);
        }
    }

    [RelayCommand]
    private void WarpToPicker()
    {
        var local = new DateTimeOffset(
            WarpDate.Year, WarpDate.Month, WarpDate.Day,
            WarpTime.Hours, WarpTime.Minutes, WarpTime.Seconds,
            TimeZoneInfo.Local.GetUtcOffset(WarpDate.DateTime));
        CenterOn(local.ToUniversalTime());
    }

    [RelayCommand]
    private void GoLive() => FollowLiveEdge();

    private static bool TryParseOffset(string token, out TimeSpan delta)
    {
        delta = default;
        if (token.Length < 3)
        {
            return false;
        }

        var sign = token[0] == '-' ? -1 : 1;
        var body = token[0] is '+' or '-' ? token[1..] : token;
        var unit = body[^1];
        if (!int.TryParse(body[..^1], out var amount))
        {
            return false;
        }

        delta = unit switch
        {
            'm' => TimeSpan.FromMinutes(sign * amount),
            'h' => TimeSpan.FromHours(sign * amount),
            _ => TimeSpan.Zero
        };
        return delta != TimeSpan.Zero || amount == 0;
    }
}
