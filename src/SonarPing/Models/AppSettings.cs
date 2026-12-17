namespace SonarPing.Models;

public sealed class AppSettings
{
    public string AppTheme { get; set; } = "System";

    // Tray & Notifications
    public bool MinimizeToTray { get; set; } = true;
    public bool CloseToTray { get; set; } = true;
    public bool NotifyOnOutage { get; set; } = true;
    public bool NotifyOnRecovery { get; set; } = true;

    /// <summary>One-shot "still running in the tray" tip after first close-to-tray.</summary>
    public bool ShownCloseToTrayTip { get; set; }

    // Probe defaults for newly added hosts
    public int DefaultIntervalSeconds { get; set; } = 5;
    public int DefaultTimeoutMs { get; set; } = 3000;
    public int DefaultWarningThresholdMs { get; set; } = 200;

    // Workbench layout
    public bool IsLeftPaneVisible { get; set; } = true;
    public double LeftPaneWidth { get; set; } = 280;
    public bool IsDiagnosticsPaneVisible { get; set; } = true;
    public double DiagnosticsPaneHeight { get; set; } = 210;
    public bool IsToolbarVisible { get; set; } = true;
    public bool IsStatusBarVisible { get; set; } = true;
    public double DefaultChartHeight { get; set; } = 220;

    // Workspace
    public string? ActiveWorkspacePath { get; set; }
    public List<HostConfig> Hosts { get; set; } = new();
}

/// <summary>Portable host-list profile saved/loaded via File -> Open / Save / Save As.</summary>
public sealed class WorkspaceProfile
{
    public int SchemaVersion { get; set; } = 2;
    public string SavedAtUtc { get; set; } = DateTimeOffset.UtcNow.ToString("o");
    public List<HostConfig> Hosts { get; set; } = new();
}
