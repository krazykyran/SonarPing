using System.Collections.ObjectModel;
using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SonarPing.Models;
using SonarPing.Services;
using Windows.ApplicationModel.DataTransfer;

namespace SonarPing.ViewModels;

public partial class DiagnosticsViewModel : ObservableObject, IDiagnosticsSink
{
    private const int MaxDiagnostics = 500;

    [ObservableProperty]
    private bool _showInfoDiagnostics = true;

    [ObservableProperty]
    private bool _showWarningDiagnostics = true;

    [ObservableProperty]
    private bool _showErrorDiagnostics = true;

    [ObservableProperty]
    private string _diagnosticSearchText = string.Empty;

    [ObservableProperty]
    private int _infoCount;

    [ObservableProperty]
    private int _warningCount;

    [ObservableProperty]
    private int _errorCount;

    [ObservableProperty]
    private bool _isPaused;

    [ObservableProperty]
    private DiagnosticEntry? _selectedEntry;

    public ObservableCollection<DiagnosticEntry> Diagnostics { get; } = new();

    public ObservableCollection<DiagnosticEntry> FilteredDiagnostics { get; } = new();

    public string PauseLabel => IsPaused ? "Resume" : "Pause";

    public void Add(
        DiagnosticSeverity severity,
        string message,
        DateTimeOffset? timestamp = null)
    {
        AddEntry(new DiagnosticEntry
        {
            Timestamp = timestamp ?? DateTimeOffset.UtcNow,
            Severity = severity,
            Message = message
        });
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

        return entry.Message.Contains(query, StringComparison.OrdinalIgnoreCase)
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

    partial void OnIsPausedChanged(bool value) => OnPropertyChanged(nameof(PauseLabel));

    [RelayCommand]
    private void TogglePause() => IsPaused = !IsPaused;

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
        $"{entry.TimeText}\t{entry.SeverityLabel}\t{entry.Message}";

    private static void SetClipboard(string text)
    {
        var package = new DataPackage();
        package.SetText(text);
        Clipboard.SetContent(package);
    }
}
