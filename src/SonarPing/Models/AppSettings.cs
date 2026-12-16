namespace SonarPing.Models;

public sealed class AppSettings
{
    public string Host { get; set; } = "8.8.8.8";
    public int IntervalSeconds { get; set; } = 5;
    public int TimeoutMs { get; set; } = 3000;
    public double WarningMultiplier { get; set; } = 2.0;
    public int RollingWindow { get; set; } = 20;
}
