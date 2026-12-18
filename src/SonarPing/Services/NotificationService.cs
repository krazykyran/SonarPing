using System.Diagnostics;
using SonarPing.Models;

namespace SonarPing.Services;

/// <summary>
/// Outage / recovery alerts via Win32 tray balloons (avoids unpackaged AppNotificationManager fail-fast).
/// </summary>
public sealed class NotificationService : IDisposable
{
    private readonly SettingsService _settings;
    private bool _disposed;

    public Action<string, string>? BalloonFallback { get; set; }

    /// <summary>
    /// When true, outage/recovery balloons are suppressed (e.g. main window is visible).
    /// </summary>
    public Func<bool>? ShouldSilence { get; set; }

    public NotificationService(SettingsService settings)
    {
        _settings = settings;
    }

    public void Initialize()
    {
        // Intentionally empty: do not call AppNotificationManager.Register() when unpackaged.
    }

    public void ShowOutage(DiagnosticEntry entry)
    {
        if (!_settings.Current.NotifyOnOutage || IsSilenced())
        {
            return;
        }

        var local = entry.Timestamp.ToLocalTime();
        Show(
            $"Outage — {entry.Hostname}",
            $"{entry.Message}\n{local:yyyy-MM-dd h:mm:ss tt}");
    }

    public void ShowRecovery(DiagnosticEntry entry)
    {
        if (!_settings.Current.NotifyOnRecovery || IsSilenced())
        {
            return;
        }

        var local = entry.Timestamp.ToLocalTime();
        Show(
            $"Restored — {entry.Hostname}",
            $"{entry.Message}\n{local:yyyy-MM-dd h:mm:ss tt}");
    }

    /// <summary>Bypasses silence + outage/recovery toggles so Tools → Test Tray Notification always fires.</summary>
    public void ShowTest()
    {
        var local = DateTimeOffset.Now;
        Show(
            "SonarPing — Test",
            $"Tray notifications are working.\n{local:yyyy-MM-dd h:mm:ss tt}");
    }

    private bool IsSilenced()
    {
        try
        {
            return ShouldSilence?.Invoke() == true;
        }
        catch
        {
            return false;
        }
    }

    private void Show(string title, string body)
    {
        try
        {
            BalloonFallback?.Invoke(title, body);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Notification failed: {ex.Message}");
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        BalloonFallback = null;
        ShouldSilence = null;
    }
}
