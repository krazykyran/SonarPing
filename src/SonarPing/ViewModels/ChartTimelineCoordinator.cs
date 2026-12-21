using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace SonarPing.ViewModels;

/// <summary>
/// Single source of truth for the synchronized time axis across all visible host charts.
/// Supports 10m / 1h / 4h / 24h / 7d zoom presets, pan, Live follow, and cross-chart mouse pan/zoom sync.
/// </summary>
public sealed partial class ChartTimelineCoordinator : ObservableObject
{
    private bool _isSyncing;
    private DateTimeOffset _lastRangeAppliedUtc = DateTimeOffset.MinValue;

    [ObservableProperty]
    public partial DateTimeOffset ViewportStart { get; set; }

    [ObservableProperty]
    public partial TimeSpan ViewportWidth { get; set; }

    [ObservableProperty]
    public partial bool FollowLive { get; set; }

    [ObservableProperty]
    public partial string SelectedZoom { get; set; }

    [ObservableProperty]
    public partial string ViewportStartLabel { get; set; }

    [ObservableProperty]
    public partial string ViewportEndLabel { get; set; }

    public DateTimeOffset ViewportEnd => ViewportStart + ViewportWidth;

    /// <summary>Raised whenever viewport bounds change; sender argument is the initiating chart (if any).</summary>
    public event EventHandler<HostChartViewModel?>? TimelineChanged;

    public ChartTimelineCoordinator()
    {
        ViewportWidth = TimeSpan.FromMinutes(10);
        ViewportStart = DateTimeOffset.UtcNow - ViewportWidth;
        FollowLive = true;
        SelectedZoom = "10m";
        ViewportStartLabel = string.Empty;
        ViewportEndLabel = string.Empty;
        UpdateLabels();
    }

    public void FollowLiveEdge()
    {
        FollowLive = true;
        ApplyRange(DateTimeOffset.UtcNow - ViewportWidth, ViewportWidth, source: null);
    }

    public void AdvanceLiveIfFollowing()
    {
        if (!FollowLive)
        {
            return;
        }

        var now = DateTimeOffset.UtcNow;
        if (now - _lastRangeAppliedUtc < LiveAdvanceInterval(ViewportWidth))
        {
            return;
        }

        ApplyRange(now - ViewportWidth, ViewportWidth, source: null);
    }

    /// <summary>
    /// On wide windows one pixel spans minutes, so redrawing every chart on every sample
    /// only burns UI time. Callers must also tick this periodically to pick up throttled samples.
    /// </summary>
    private static TimeSpan LiveAdvanceInterval(TimeSpan width) =>
        width <= TimeSpan.FromHours(1)
            ? TimeSpan.Zero
            : TimeSpan.FromSeconds(Math.Min(30, width.TotalSeconds / 2880));

    public void CenterOn(DateTimeOffset instantUtc)
    {
        FollowLive = false;
        ApplyRange(instantUtc - TimeSpan.FromTicks(ViewportWidth.Ticks / 2), ViewportWidth, source: null);
    }

    public void SyncFromChart(
        HostChartViewModel source,
        DateTimeOffset newStart,
        TimeSpan newWidth,
        bool exitLiveFollow)
    {
        if (_isSyncing || newWidth <= TimeSpan.FromSeconds(5))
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
            FollowLive = false;
        }

        SelectedZoom = MatchPreset(newWidth);
        ApplyRange(newStart, newWidth, source);
    }

    private void ApplyRange(DateTimeOffset startUtc, TimeSpan width, HostChartViewModel? source)
    {
        if (_isSyncing)
        {
            return;
        }

        try
        {
            _isSyncing = true;
            _lastRangeAppliedUtc = DateTimeOffset.UtcNow;
            ViewportStart = startUtc;
            ViewportWidth = width;
            UpdateLabels();
            TimelineChanged?.Invoke(this, source);
        }
        finally
        {
            _isSyncing = false;
        }
    }

    private void UpdateLabels()
    {
        var localStart = ViewportStart.ToLocalTime();
        var localEnd = ViewportEnd.ToLocalTime();
        ViewportStartLabel = localStart.ToString("yyyy-MM-dd h:mm:ss tt");
        ViewportEndLabel = localEnd.ToString("yyyy-MM-dd h:mm:ss tt");
    }

    private static string MatchPreset(TimeSpan width)
    {
        var sec = width.TotalSeconds;
        if (Math.Abs(sec - 600) < 5) return "10m";
        if (Math.Abs(sec - 3600) < 15) return "1h";
        if (Math.Abs(sec - 14400) < 60) return "4h";
        if (Math.Abs(sec - 86400) < 120) return "24h";
        if (Math.Abs(sec - 604800) < 600) return "7d";
        return string.Empty;
    }

    [RelayCommand]
    private void GoLive() => FollowLiveEdge();

    [RelayCommand]
    private void PanLeft()
    {
        FollowLive = false;
        ApplyRange(ViewportStart - ViewportWidth, ViewportWidth, source: null);
    }

    [RelayCommand]
    private void PanRight()
    {
        FollowLive = false;
        var next = ViewportStart + ViewportWidth;
        var liveStart = DateTimeOffset.UtcNow - ViewportWidth;
        if (next > liveStart)
        {
            next = liveStart;
        }

        ApplyRange(next, ViewportWidth, source: null);
    }

    [RelayCommand]
    private void SetZoom(string token)
    {
        var width = token switch
        {
            "10m" => TimeSpan.FromMinutes(10),
            "1h" => TimeSpan.FromHours(1),
            "4h" => TimeSpan.FromHours(4),
            "24h" => TimeSpan.FromHours(24),
            "7d" => TimeSpan.FromDays(7),
            _ => ViewportWidth
        };

        SelectedZoom = token;
        if (FollowLive)
        {
            ApplyRange(DateTimeOffset.UtcNow - width, width, source: null);
            return;
        }

        var end = ViewportEnd;
        ApplyRange(end - width, width, source: null);
    }
}
