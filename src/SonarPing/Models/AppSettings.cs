namespace SonarPing.Models;

public sealed class AppSettings
{
    public string Host { get; set; } = "8.8.8.8";
    public int IntervalSeconds { get; set; } = 5;
    public int TimeoutMs { get; set; } = 3000;
    public double WarningMultiplier { get; set; } = 2.0;
    public int RollingWindow { get; set; } = 20;

    public bool MinimizeToTray { get; set; } = true;
    public bool CloseToTray { get; set; } = true;
    public bool NotifyOnOutage { get; set; } = true;
    public bool NotifyOnRecovery { get; set; } = true;

    /// <summary>One-shot "still running in the tray" tip after first close-to-tray.</summary>
    public bool ShownCloseToTrayTip { get; set; }
}
