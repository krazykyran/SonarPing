using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.UI.Xaml.Media;
using SonarPing.Models;
using Windows.UI;

namespace SonarPing.ViewModels;

public enum HostHealthState
{
    Idle,
    Good,
    Warning,
    Offline
}

/// <summary>
/// Observable item for a single host in the left Hosts explorer pane.
/// Tracks live resolved IP, health dot, and 10-minute rolling min/avg/max RTT.
/// </summary>
public sealed partial class HostViewModel : ObservableObject
{
    private static readonly SolidColorBrush GoodBrush = new(Color.FromArgb(255, 16, 124, 16));
    private static readonly SolidColorBrush WarningBrush = new(Color.FromArgb(255, 224, 159, 36));
    private static readonly SolidColorBrush OfflineBrush = new(Color.FromArgb(255, 217, 48, 37));
    private static readonly SolidColorBrush IdleBrush = new(Color.FromArgb(255, 138, 138, 138));

    private static readonly TimeSpan RollingWindow = TimeSpan.FromMinutes(10);
    private readonly Queue<(DateTimeOffset TimestampUtc, long? RttMs, bool Success)> _recentSamples = new();

    public HostConfig Config { get; private set; }

    public Guid Id => Config.Id;
    public string IdString => Config.Id.ToString("D");

    [ObservableProperty]
    public partial string DisplayName { get; set; }

    [ObservableProperty]
    public partial string Address { get; set; }

    [ObservableProperty]
    public partial ProbeType ProbeType { get; set; }

    [ObservableProperty]
    public partial string ResolvedIp { get; set; }

    [ObservableProperty]
    public partial string StatsText { get; set; }

    [ObservableProperty]
    public partial HostHealthState HealthState { get; set; }

    [ObservableProperty]
    public partial bool IsEnabled { get; set; }

    [ObservableProperty]
    public partial bool IsCharted { get; set; }

    [ObservableProperty]
    public partial bool IsSelectedForExport { get; set; }

    public string ProbeGlyph => ProbeTypeInfo.GetGlyph(ProbeType);

    public string ProbeTag
    {
        get
        {
            var name = ProbeTypeInfo.GetDisplayName(ProbeType);
            return ProbeType switch
            {
                ProbeType.Tcp or ProbeType.Ssh or ProbeType.Telnet
                    or ProbeType.Dns or ProbeType.Ntp or ProbeType.SnmpV2c or ProbeType.Grpc
                    when Config.EffectivePort > 0 => $"{name}:{Config.EffectivePort}",
                _ => name
            };
        }
    }

    public string SubtitleText
    {
        get
        {
            var ipOrAddr = string.IsNullOrWhiteSpace(ResolvedIp) ? Address : ResolvedIp;
            return $"{ipOrAddr} · {ProbeTag}";
        }
    }

    public SolidColorBrush StatusBrush => HealthState switch
    {
        HostHealthState.Good => GoodBrush,
        HostHealthState.Warning => WarningBrush,
        HostHealthState.Offline => OfflineBrush,
        _ => IdleBrush
    };

    public string StatusTooltip => HealthState switch
    {
        HostHealthState.Good => "Online (Good)",
        HostHealthState.Warning => $"High latency (> {Config.WarningThresholdMs} ms)",
        HostHealthState.Offline => "Offline / Outage",
        _ => IsEnabled ? "Idle / Waiting" : "Paused"
    };

    public double ItemOpacity => IsEnabled ? 1.0 : 0.55;

    public event EventHandler<HostViewModel>? ChartToggled;

    public HostViewModel(HostConfig config)
    {
        Config = config;
        DisplayName = string.Empty;
        Address = string.Empty;
        ResolvedIp = string.Empty;
        StatsText = "-- / -- / -- ms";
        HealthState = HostHealthState.Idle;
        SyncFromConfig();
    }

    public void UpdateConfig(HostConfig updated)
    {
        Config = updated;
        SyncFromConfig();
    }

    public void SeedRecentSamples(IReadOnlyList<PingSample> samples)
    {
        _recentSamples.Clear();
        var cutoff = DateTimeOffset.UtcNow - RollingWindow;
        PingSample? last = null;
        foreach (var s in samples)
        {
            last = s;
            if (!string.IsNullOrWhiteSpace(s.ResolvedIp))
            {
                ResolvedIp = s.ResolvedIp;
            }

            if (s.TimestampUtc >= cutoff)
            {
                _recentSamples.Enqueue((s.TimestampUtc, s.RttMs, s.Success));
            }
        }

        if (last is not null && last.TimestampUtc >= cutoff)
        {
            UpdateHealthFromSample(last);
        }

        RecomputeStats();
    }

    public void OnSample(PingSample sample)
    {
        if (!string.IsNullOrWhiteSpace(sample.ResolvedIp))
        {
            ResolvedIp = sample.ResolvedIp;
        }

        _recentSamples.Enqueue((sample.TimestampUtc, sample.RttMs, sample.Success));
        PruneOldSamples(sample.TimestampUtc);
        UpdateHealthFromSample(sample);
        RecomputeStats();
    }

    public void SetIdle()
    {
        HealthState = HostHealthState.Idle;
    }

    private void SyncFromConfig()
    {
        DisplayName = Config.EffectiveName;
        Address = Config.Address;
        ProbeType = Config.ProbeType;
        IsEnabled = Config.IsEnabled;
        IsCharted = Config.IsCharted;
        OnPropertyChanged(nameof(ProbeGlyph));
        OnPropertyChanged(nameof(ProbeTag));
        OnPropertyChanged(nameof(SubtitleText));
        OnPropertyChanged(nameof(StatusTooltip));
        OnPropertyChanged(nameof(ItemOpacity));
    }

    private void UpdateHealthFromSample(PingSample sample)
    {
        if (!IsEnabled)
        {
            HealthState = HostHealthState.Idle;
            return;
        }

        if (!sample.Success)
        {
            HealthState = HostHealthState.Offline;
            return;
        }

        HealthState = sample.RttMs is long rtt && rtt > Config.WarningThresholdMs
            ? HostHealthState.Warning
            : HostHealthState.Good;
    }

    private void PruneOldSamples(DateTimeOffset nowUtc)
    {
        var cutoff = nowUtc - RollingWindow;
        while (_recentSamples.Count > 0 && _recentSamples.Peek().TimestampUtc < cutoff)
        {
            _recentSamples.Dequeue();
        }
    }

    private void RecomputeStats()
    {
        long min = long.MaxValue;
        long max = long.MinValue;
        long sum = 0;
        var count = 0;

        foreach (var item in _recentSamples)
        {
            if (item.Success && item.RttMs is long rtt && rtt >= 0)
            {
                if (rtt < min) min = rtt;
                if (rtt > max) max = rtt;
                sum += rtt;
                count++;
            }
        }

        if (count == 0)
        {
            StatsText = "-- / -- / -- ms";
            return;
        }

        var avg = (long)Math.Round(sum / (double)count);
        StatsText = $"{min} / {avg} / {max} ms";
    }

    partial void OnResolvedIpChanged(string value) => OnPropertyChanged(nameof(SubtitleText));
    partial void OnAddressChanged(string value) => OnPropertyChanged(nameof(SubtitleText));
    partial void OnProbeTypeChanged(ProbeType value)
    {
        OnPropertyChanged(nameof(ProbeGlyph));
        OnPropertyChanged(nameof(ProbeTag));
        OnPropertyChanged(nameof(SubtitleText));
    }

    partial void OnHealthStateChanged(HostHealthState value)
    {
        OnPropertyChanged(nameof(StatusBrush));
        OnPropertyChanged(nameof(StatusTooltip));
    }

    partial void OnIsEnabledChanged(bool value)
    {
        Config.IsEnabled = value;
        if (!value)
        {
            HealthState = HostHealthState.Idle;
        }

        OnPropertyChanged(nameof(ItemOpacity));
        OnPropertyChanged(nameof(StatusTooltip));
    }

    partial void OnIsChartedChanged(bool value)
    {
        if (Config.IsCharted != value)
        {
            Config.IsCharted = value;
        }

        ChartToggled?.Invoke(this, this);
    }
}
