using SonarPing.Models;

namespace SonarPing.Data;

public sealed class SettingsRepository
{
    private readonly SqliteDb _db;

    public SettingsRepository(SqliteDb db) => _db = db;

    public AppSettings Load()
    {
        return _db.Run(connection =>
        {
            var settings = new AppSettings();
            using var cmd = connection.CreateCommand();
            cmd.CommandText = "SELECT key, value FROM settings;";
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                var key = reader.GetString(0);
                var value = reader.GetString(1);
                switch (key)
                {
                    case "Host":
                        settings.Host = value;
                        break;
                    case "IntervalSeconds" when int.TryParse(value, out var interval):
                        settings.IntervalSeconds = interval;
                        break;
                    case "TimeoutMs" when int.TryParse(value, out var timeout):
                        settings.TimeoutMs = timeout;
                        break;
                    case "WarningThresholdMs" when int.TryParse(value, out var warningThresholdMs):
                        settings.WarningThresholdMs = warningThresholdMs;
                        break;
                    case "MinimizeToTray" when bool.TryParse(value, out var minimizeToTray):
                        settings.MinimizeToTray = minimizeToTray;
                        break;
                    case "CloseToTray" when bool.TryParse(value, out var closeToTray):
                        settings.CloseToTray = closeToTray;
                        break;
                    case "NotifyOnOutage" when bool.TryParse(value, out var notifyOutage):
                        settings.NotifyOnOutage = notifyOutage;
                        break;
                    case "NotifyOnRecovery" when bool.TryParse(value, out var notifyRecovery):
                        settings.NotifyOnRecovery = notifyRecovery;
                        break;
                    case "ShownCloseToTrayTip" when bool.TryParse(value, out var shownTip):
                        settings.ShownCloseToTrayTip = shownTip;
                        break;
                }
            }

            return settings;
        });
    }

    public void Save(AppSettings settings)
    {
        Upsert("Host", settings.Host);
        Upsert("IntervalSeconds", settings.IntervalSeconds.ToString());
        Upsert("TimeoutMs", settings.TimeoutMs.ToString());
        Upsert("WarningThresholdMs", settings.WarningThresholdMs.ToString());
        Upsert("MinimizeToTray", settings.MinimizeToTray.ToString());
        Upsert("CloseToTray", settings.CloseToTray.ToString());
        Upsert("NotifyOnOutage", settings.NotifyOnOutage.ToString());
        Upsert("NotifyOnRecovery", settings.NotifyOnRecovery.ToString());
        Upsert("ShownCloseToTrayTip", settings.ShownCloseToTrayTip.ToString());
        DeleteLegacyKeys();
    }

    private void DeleteLegacyKeys()
    {
        _db.Run(connection =>
        {
            using var cmd = connection.CreateCommand();
            cmd.CommandText = "DELETE FROM settings WHERE key IN ('WarningMultiplier', 'RollingWindow');";
            cmd.ExecuteNonQuery();
        });
    }

    private void Upsert(string key, string value)
    {
        _db.Run(connection =>
        {
            using var cmd = connection.CreateCommand();
            cmd.CommandText =
                """
                INSERT INTO settings(key, value) VALUES ($key, $value)
                ON CONFLICT(key) DO UPDATE SET value = excluded.value;
                """;
            cmd.Parameters.AddWithValue("$key", key);
            cmd.Parameters.AddWithValue("$value", value);
            cmd.ExecuteNonQuery();
        });
    }
}
