using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SonarPing.Data;
using SonarPing.Models;
using SonarPing.Services;
using Windows.ApplicationModel.DataTransfer;

namespace SonarPing.ViewModels;

public sealed partial class DiagnosticsViewModel : ObservableObject, IDiagnosticsSink
{
    private const int MaxDiagnostics = 500;
    private readonly DiagnosticsRepository _repo;

    [ObservableProperty]
    public partial bool ShowInfoDiagnostics { get; set; }

    [ObservableProperty]
    public partial bool ShowWarningDiagnostics { get; set; }

    [ObservableProperty]
    public partial bool ShowErrorDiagnostics { get; set; }

    [ObservableProperty]
    public partial string DiagnosticSearchText { get; set; }

    [ObservableProperty]
    public partial int InfoCount { get; set; }

    [ObservableProperty]
    public partial int WarningCount { get; set; }

    [ObservableProperty]
    public partial int ErrorCount { get; set; }

    [ObservableProperty]
    public partial DiagnosticEntry? SelectedEntry { get; set; }

    public ObservableCollection<DiagnosticEntry> Diagnostics { get; } = new();

    public ObservableCollection<DiagnosticEntry> FilteredDiagnostics { get; } = new();

    public DiagnosticsViewModel(DiagnosticsRepository repo)
    {
        _repo = repo;
        ShowInfoDiagnostics = true;
        ShowWarningDiagnostics = true;
        ShowErrorDiagnostics = true;
        DiagnosticSearchText = string.Empty;
    }

    public void LoadRecent(int limit = 200)
    {
        foreach (var entry in _repo.GetRecent(limit))
        {
            AddEntry(entry);
        }
    }

    public void Add(
        DiagnosticSeverity severity,
        string hostname,
        string message,
        DiagnosticKind kind = DiagnosticKind.System,
        string? hostId = null,
        long? sampleId = null,
        DateTimeOffset? timestamp = null,
        bool persist = true)
    {
        var entry = new DiagnosticEntry
        {
            Timestamp = timestamp ?? DateTimeOffset.UtcNow,
            Severity = severity,
            Kind = kind,
            HostId = hostId,
            Hostname = string.IsNullOrWhiteSpace(hostname) ? "App" : hostname,
            Message = message,
            SampleId = sampleId
        };

        if (persist)
        {
            try
            {
                _repo.Insert(entry);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"Failed to persist diagnostic: {ex.Message}");
            }
        }

        AddEntry(entry);
    }

    public void AddEntry(DiagnosticEntry entry)
    {
        Diagnostics.Add(entry);
        while (Diagnostics.Count > MaxDiagnostics)
        {
            var removed = Diagnostics[0];
            Diagnostics.RemoveAt(0);
            FilteredDiagnostics.Remove(removed);
        }

        UpdateCounts();

        if (MatchesCurrentFilter(entry))
        {
            FilteredDiagnostics.Add(entry);
        }
    }

    private void UpdateCounts()
    {
        InfoCount = Diagnostics.Count(d => d.Severity == DiagnosticSeverity.Info);
        WarningCount = Diagnostics.Count(d => d.Severity == DiagnosticSeverity.Warning);
        ErrorCount = Diagnostics.Count(d => d.Severity == DiagnosticSeverity.Error);
    }

    private bool MatchesCurrentFilter(DiagnosticEntry entry)
    {
        var matchesSeverity = entry.Severity switch
        {
            DiagnosticSeverity.Info => ShowInfoDiagnostics,
            DiagnosticSeverity.Warning => ShowWarningDiagnostics,
            DiagnosticSeverity.Error => ShowErrorDiagnostics,
            _ => true
        };

        if (!matchesSeverity)
        {
            return false;
        }

        var query = DiagnosticSearchText.Trim();
        if (string.IsNullOrEmpty(query))
        {
            return true;
        }

        return entry.Hostname.Contains(query, StringComparison.OrdinalIgnoreCase)
            || entry.Message.Contains(query, StringComparison.OrdinalIgnoreCase)
            || entry.SeverityLabel.Contains(query, StringComparison.OrdinalIgnoreCase);
    }

    private void RefreshDiagnosticsView()
    {
        UpdateCounts();

        FilteredDiagnostics.Clear();
        foreach (var entry in Diagnostics)
        {
            if (MatchesCurrentFilter(entry))
            {
                FilteredDiagnostics.Add(entry);
            }
        }
    }

    partial void OnShowInfoDiagnosticsChanged(bool value) => RefreshDiagnosticsView();
    partial void OnShowWarningDiagnosticsChanged(bool value) => RefreshDiagnosticsView();
    partial void OnShowErrorDiagnosticsChanged(bool value) => RefreshDiagnosticsView();
    partial void OnDiagnosticSearchTextChanged(string value) => RefreshDiagnosticsView();

    public void RemoveForHost(string hostId)
    {
        for (var i = Diagnostics.Count - 1; i >= 0; i--)
        {
            if (string.Equals(Diagnostics[i].HostId, hostId, StringComparison.OrdinalIgnoreCase))
            {
                if (SelectedEntry == Diagnostics[i])
                {
                    SelectedEntry = null;
                }

                Diagnostics.RemoveAt(i);
            }
        }

        RefreshDiagnosticsView();
    }

    [RelayCommand]
    private void Clear()
    {
        Diagnostics.Clear();
        SelectedEntry = null;
        RefreshDiagnosticsView();
    }

    [RelayCommand]
    private void CopySelected()
    {
        if (SelectedEntry is null)
        {
            return;
        }

        SetClipboard(FormatLine(SelectedEntry));
    }

    [RelayCommand]
    private void CopyAll()
    {
        if (FilteredDiagnostics.Count == 0)
        {
            return;
        }

        var sb = new StringBuilder();
        foreach (var entry in FilteredDiagnostics)
        {
            sb.AppendLine(FormatLine(entry));
        }

        SetClipboard(sb.ToString());
    }

    private static string FormatLine(DiagnosticEntry entry) =>
        $"{entry.TimeText}\t{entry.SeverityLabel}\t{entry.Hostname}\t{entry.Message}";

    private static void SetClipboard(string text)
    {
        var package = new DataPackage();
        package.SetText(text);
        Clipboard.SetContent(package);
    }
}
