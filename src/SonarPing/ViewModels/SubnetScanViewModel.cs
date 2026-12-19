using System.Collections.ObjectModel;
using System.Net;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SonarPing.Models;
using SonarPing.Services.Network;

namespace SonarPing.ViewModels;

public sealed partial class ScanCellViewModel : ObservableObject
{
    [ObservableProperty] private bool _success;
    [ObservableProperty] private long? _rttMs;
    [ObservableProperty] private string _display = "—";

    public void Apply(ScanCellResult result)
    {
        Success = result.Success;
        RttMs = result.RttMs;
        Display = result.Success
            ? (result.RttMs is long ms ? $"{ms}ms" : "")
            : "—";
    }
}

public sealed partial class ScanHostRowViewModel : ObservableObject
{
    public ScanHostRowViewModel(IPAddress address)
    {
        Address = address;
        AddressText = address.ToString();
        foreach (var col in ScanColumnInfo.All)
        {
            Cells[col] = new ScanCellViewModel();
        }
    }

    public IPAddress Address { get; }
    public string AddressText { get; }
    public Dictionary<ScanColumnKind, ScanCellViewModel> Cells { get; } = new();

    [ObservableProperty] private bool _isKnownHost;
    [ObservableProperty] private string _ipDisplay = string.Empty;

    public void RefreshIpDisplay() =>
        IpDisplay = IsKnownHost ? $"★ {AddressText}" : AddressText;

    public ScanCellViewModel Cell(ScanColumnKind kind) => Cells[kind];
}

public sealed partial class SubnetScanViewModel : ObservableObject
{
    private readonly Func<IReadOnlyList<HostConfig>> _getHosts;
    private readonly Func<HostConfig, Task> _addHostAsync;
    private readonly AppSettings _defaults;
    private CancellationTokenSource? _scanCts;
    private readonly object _rowGate = new();
    private readonly Dictionary<string, ScanHostRowViewModel> _rowMap = new(StringComparer.Ordinal);
    private bool _suppressAdapterOverwrite;

    public SubnetScanViewModel(
        Func<IReadOnlyList<HostConfig>> getHosts,
        Func<HostConfig, Task> addHostAsync,
        AppSettings defaults)
    {
        _getHosts = getHosts;
        _addHostAsync = addHostAsync;
        _defaults = defaults;
        Columns = ScanColumnInfo.All.ToList();
        RefreshAdapters();
    }

    public IReadOnlyList<ScanColumnKind> Columns { get; }

    public ObservableCollection<NetworkAdapterInfo> Adapters { get; } = new();
    public ObservableCollection<ScanHostRowViewModel> Rows { get; } = new();

    [ObservableProperty] private NetworkAdapterInfo? _selectedAdapter;
    [ObservableProperty] private string _subnetText = string.Empty;
    [ObservableProperty] private bool _isScanning;
    [ObservableProperty] private string _startStopLabel = "Start Scan";
    [ObservableProperty] private string _progressText = string.Empty;
    [ObservableProperty] private string _statusText = "Ready";
    [ObservableProperty] private string _modeText = string.Empty;
    [ObservableProperty] private bool _canAddFromGrid;
    [ObservableProperty] private string _footerHint = "★ = already in workbench · click a green cell after scan to add host";

    partial void OnSelectedAdapterChanged(NetworkAdapterInfo? value)
    {
        if (_suppressAdapterOverwrite || value is null)
        {
            return;
        }

        SubnetText = value.Cidr;
        UpdateModeText();
    }

    partial void OnSubnetTextChanged(string value) => UpdateModeText();

    public void RefreshAdapters()
    {
        var list = NetworkAdapterInfo.EnumerateIPv4LanAdapters();
        Adapters.Clear();
        foreach (var a in list)
        {
            Adapters.Add(a);
        }

        _suppressAdapterOverwrite = true;
        try
        {
            SelectedAdapter = Adapters.FirstOrDefault();
            if (SelectedAdapter is not null)
            {
                SubnetText = SelectedAdapter.Cidr;
            }
        }
        finally
        {
            _suppressAdapterOverwrite = false;
        }

        UpdateModeText();
        RefreshKnownFlags();
    }

    public void RefreshKnownFlags()
    {
        var knownIps = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var h in _getHosts())
        {
            if (TryExtractIp(h.Address, out var ip))
            {
                knownIps.Add(ip);
            }
        }

        foreach (var row in Rows)
        {
            row.IsKnownHost = knownIps.Contains(row.AddressText);
            row.RefreshIpDisplay();
        }
    }

    private void UpdateModeText()
    {
        if (SelectedAdapter is null
            || !SubnetMath.TryParseCidrOrHost(SubnetText, out var net, out var prefix, out _))
        {
            ModeText = string.Empty;
            return;
        }

        var onLink = SubnetScanService.IsOnLink(SelectedAdapter, net, prefix);
        var count = SubnetMath.HostCount(net, prefix);
        if (prefix >= 32)
        {
            ModeText = onLink ? "Single host (on-link)" : "Single host via gateway";
        }
        else if (!onLink)
        {
            ModeText = $"Off-link · {count} host(s) · unicast via gateway · broadcast omitted";
        }
        else
        {
            ModeText = $"On-link · {count} host(s) · broadcast + sweep";
        }
    }

    [RelayCommand]
    private async Task ToggleScanAsync()
    {
        if (IsScanning)
        {
            _scanCts?.Cancel();
            return;
        }

        if (SelectedAdapter is null)
        {
            StatusText = "Select a network adapter.";
            return;
        }

        if (!SubnetMath.TryParseCidrOrHost(SubnetText, out var net, out var prefix, out var error))
        {
            StatusText = error ?? "Invalid subnet.";
            return;
        }

        var hostCount = SubnetMath.HostCount(net, prefix);
        if (hostCount > SubnetScanService.WarnHostThreshold)
        {
            var ok = await RequestConfirmAsync(
                $"This range has {hostCount:N0} hosts (larger than a typical /24).\n\nContinue with the scan?",
                "Large subnet").ConfigureAwait(true);
            if (!ok)
            {
                return;
            }
        }

        if (hostCount > SubnetScanService.SecondConfirmHostThreshold)
        {
            var ok2 = await RequestConfirmAsync(
                $"This range has {hostCount:N0} hosts (over 4,096).\n\nThe scan may take a long time and open many sockets.\n\nAre you sure you want to continue?",
                "Are you sure?").ConfigureAwait(true);
            if (!ok2)
            {
                return;
            }
        }

        ClearResults();
        IsScanning = true;
        CanAddFromGrid = false;
        StartStopLabel = "Stop Scan";
        StatusText = "Scanning…";
        _scanCts = new CancellationTokenSource();
        var onLink = SubnetScanService.IsOnLink(SelectedAdapter, net, prefix);
        var service = new SubnetScanService();

        var progress = new Progress<SubnetScanProgress>(p =>
        {
            ProgressText = FormatStatusStrip(p);
            StatusText = p.Message;
        });

        var cellProgress = new Progress<HostScanProgress>(ApplyCell);

        try
        {
            await service.RunAsync(
                SelectedAdapter,
                net,
                prefix,
                onLink,
                progress,
                cellProgress,
                _scanCts.Token).ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            StatusText = "Stopped.";
        }
        catch (Exception ex)
        {
            StatusText = $"Scan failed: {ex.GetBaseException().Message}";
        }
        finally
        {
            IsScanning = false;
            StartStopLabel = "Start Scan";
            CanAddFromGrid = true;
            _scanCts?.Dispose();
            _scanCts = null;
            RefreshKnownFlags();

            if (Rows.Count == 0)
            {
                FooterHint =
                    "No hosts responded. Check Windows Firewall / ICMP, try Run as Administrator for broadcast discovery, or verify the subnet.";
                StatusText = "Done — 0 hosts. " + FooterHint;
            }
            else
            {
                FooterHint = "★ = already in workbench · click a green cell to add host";
                if (!StatusText.StartsWith("Done", StringComparison.OrdinalIgnoreCase)
                    && !StatusText.StartsWith("Stopped", StringComparison.OrdinalIgnoreCase))
                {
                    StatusText = $"Done · {Rows.Count} host(s)";
                }
            }
        }
    }

    public Func<string, string, Task<bool>>? ConfirmAsync { get; set; }

    private Task<bool> RequestConfirmAsync(string message, string title) =>
        ConfirmAsync?.Invoke(message, title) ?? Task.FromResult(true);

    private void ClearResults()
    {
        lock (_rowGate)
        {
            _rowMap.Clear();
            Rows.Clear();
        }
    }

    private void ApplyCell(HostScanProgress update)
    {
        var key = update.Address.ToString();
        ScanHostRowViewModel row;
        var created = false;
        lock (_rowGate)
        {
            if (!_rowMap.TryGetValue(key, out row!))
            {
                row = new ScanHostRowViewModel(update.Address);
                _rowMap[key] = row;
                created = true;
            }
        }

        if (created)
        {
            InsertSorted(row);
            row.IsKnownHost = _getHosts().Any(h =>
                TryExtractIp(h.Address, out var hip) &&
                string.Equals(hip, row.AddressText, StringComparison.OrdinalIgnoreCase));
            row.RefreshIpDisplay();
        }

        row.Cell(update.Column).Apply(update.Result);
    }

    private void InsertSorted(ScanHostRowViewModel row)
    {
        var value = SubnetMath.ToUInt32(row.Address);
        var index = 0;
        while (index < Rows.Count && SubnetMath.ToUInt32(Rows[index].Address) < value)
        {
            index++;
        }

        Rows.Insert(index, row);
        row.RefreshIpDisplay();
    }

    public async Task AddFromCellAsync(ScanHostRowViewModel row, ScanColumnKind column)
    {
        if (!CanAddFromGrid || IsScanning)
        {
            return;
        }

        var cell = row.Cell(column);
        if (!cell.Success)
        {
            return;
        }

        foreach (var existing in _getHosts())
        {
            if (ScanColumnInfo.MatchesExisting(existing, row.AddressText, column))
            {
                StatusText = $"Already monitoring {row.AddressText} ({ScanColumnInfo.Header(column)}).";
                return;
            }
        }

        var host = ScanColumnInfo.CreateHostPreset(row.AddressText, column, _defaults);
        await _addHostAsync(host).ConfigureAwait(true);
        RefreshKnownFlags();
        StatusText = $"Added {host.EffectiveName} ({ProbeTypeInfo.GetDisplayName(host.ProbeType)}).";
    }

    public void CancelIfNeeded()
    {
        _scanCts?.Cancel();
    }

    private string FormatStatusStrip(SubnetScanProgress p)
    {
        var phase = p.Phase switch
        {
            SubnetScanPhase.Broadcast => "Broadcast",
            SubnetScanPhase.Priority => "Priority",
            SubnetScanPhase.Sweep => "Sweep",
            SubnetScanPhase.Done => "Done",
            SubnetScanPhase.Stopped => "Stopped",
            _ => p.Phase.ToString()
        };

        var parts = new List<string> { phase, $"{p.CompletedHosts} / {p.TotalHosts}" };
        if (!string.IsNullOrWhiteSpace(p.ElapsedText))
        {
            parts.Add(p.ElapsedText);
        }

        if (!string.IsNullOrWhiteSpace(ModeText))
        {
            parts.Add(ModeText);
        }

        return string.Join("  ·  ", parts);
    }

    private static bool TryExtractIp(string address, out string ip)
    {
        ip = address.Trim();
        if (Uri.TryCreate(address, UriKind.Absolute, out var uri) && !string.IsNullOrEmpty(uri.Host))
        {
            ip = uri.Host;
        }

        return IPAddress.TryParse(ip, out _);
    }
}
