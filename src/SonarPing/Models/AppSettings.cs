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

    // Main window placement (DIP-like AppWindow units)
    public int? WindowX { get; set; }
    public int? WindowY { get; set; }
    public int WindowWidth { get; set; } = 1280;
    public int WindowHeight { get; set; } = 840;
    public bool WindowMaximized { get; set; }

    /// <summary>
    /// Legacy workspace path from older builds. Ignored at runtime; kept so old
    /// settings.json / SQLite blobs still deserialize cleanly during migration.
    /// </summary>
    public string? ActiveWorkspacePath { get; set; }

    public List<HostConfig> Hosts { get; set; } = new();
}

/// <summary>Portable host-list document for File → Import / Export Hosts (JSON only).</summary>
public sealed class HostsExportDocument
{
    public int SchemaVersion { get; set; } = 2;
    public string SavedAtUtc { get; set; } = DateTimeOffset.UtcNow.ToString("o");
    public List<HostConfig> Hosts { get; set; } = new();
}
