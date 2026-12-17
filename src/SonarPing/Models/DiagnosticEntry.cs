using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace SonarPing.Models;

public enum DiagnosticSeverity
{
    Info,
    Warning,
    Error
}

public enum DiagnosticKind
{
    Connected,
    Outage,
    Recovery,
    HighLatency,
    System
}

/// <summary>
/// A single signal-only row in the diagnostics log pane & SQLite diagnostics table.
/// </summary>
public sealed class DiagnosticEntry
{
    private static readonly SolidColorBrush ErrorBrush = CreateBrush(255, 232, 74, 74);
    private static readonly SolidColorBrush WarningBrush = CreateBrush(255, 224, 159, 36);
    private static readonly SolidColorBrush InfoBrush = CreateBrush(255, 58, 150, 221);

    private static readonly SolidColorBrush ErrorRowBrush = CreateBrush(28, 232, 74, 74);
    private static readonly SolidColorBrush WarningRowBrush = CreateBrush(28, 224, 159, 36);
    private static readonly SolidColorBrush InfoRowBrush = CreateBrush(0, 0, 0, 0);

    public long Id { get; set; }

    public DateTimeOffset Timestamp { get; init; } = DateTimeOffset.UtcNow;

    public DiagnosticSeverity Severity { get; init; } = DiagnosticSeverity.Info;

    public DiagnosticKind Kind { get; init; } = DiagnosticKind.System;

    public string? HostId { get; init; }

    public string Hostname { get; init; } = "App";

    public string Message { get; init; } = string.Empty;

    public long? SampleId { get; init; }

    public string TimeText => Timestamp.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss");

    public string SeverityLabel => Severity switch
    {
        DiagnosticSeverity.Error => "ERROR",
        DiagnosticSeverity.Warning => "WARN",
        _ => "INFO"
    };

    public string IconGlyph => Severity switch
    {
        DiagnosticSeverity.Error => "\uEA39",
        DiagnosticSeverity.Warning => "\uE7BA",
        _ => "\uE946"
    };

    public SolidColorBrush SeverityBrush => Severity switch
    {
        DiagnosticSeverity.Error => ErrorBrush,
        DiagnosticSeverity.Warning => WarningBrush,
        _ => InfoBrush
    };

    public SolidColorBrush RowBackgroundBrush => Severity switch
    {
        DiagnosticSeverity.Error => ErrorRowBrush,
        DiagnosticSeverity.Warning => WarningRowBrush,
        _ => InfoRowBrush
    };

    private static SolidColorBrush CreateBrush(byte a, byte r, byte g, byte b) =>
        new(Color.FromArgb(a, r, g, b));
}
