using System.Diagnostics;
using SonarPing.Data;
using SonarPing.Models;

namespace SonarPing.Services;

/// <summary>
/// Outage / recovery alerts. Prefer tray balloons on unpackaged builds —
/// AppNotificationManager.Register() can fail-fast (CoreMessagingXP) without identity.
/// </summary>
public sealed class NotificationService : IDisposable
{
    private readonly SettingsRepository _settings;
    private bool _disposed;

    /// <summary>Optional tray balloon fallback (title, body).</summary>
    public Action<string, string>? BalloonFallback { get; set; }

    public NotificationService(SettingsRepository settings)
    {
        _settings = settings;
    }

    public void Initialize()
    {
        // Intentionally empty: do not call AppNotificationManager.Register() when unpackaged.
    }

    public void ShowOutage(PingEvent evt)
    {
        var settings = _settings.Load();
        if (!settings.NotifyOnOutage)
        {
            return;
        }

        var local = evt.TimestampUtc.ToLocalTime();
        Show(
            "Outage",
            $"{evt.Message}\n{local:yyyy-MM-dd h:mm:ss tt}",
            evt.TimestampUtc);
    }

    public void ShowRecovery(PingEvent evt)
    {
        var settings = _settings.Load();
        if (!settings.NotifyOnRecovery)
        {
            return;
        }

        var local = evt.TimestampUtc.ToLocalTime();
        Show(
            "Restored",
            $"{evt.Message}\n{local:yyyy-MM-dd h:mm:ss tt}",
            evt.TimestampUtc);
    }

    private void Show(string title, string body, DateTimeOffset timestampUtc)
    {
        try
        {
            _ = timestampUtc;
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
    }
}
