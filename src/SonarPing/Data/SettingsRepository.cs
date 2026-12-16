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
                    case "WarningMultiplier" when double.TryParse(value, out var multiplier):
                        settings.WarningMultiplier = multiplier;
                        break;
                    case "RollingWindow" when int.TryParse(value, out var window):
                        settings.RollingWindow = window;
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
        Upsert("WarningMultiplier", settings.WarningMultiplier.ToString(System.Globalization.CultureInfo.InvariantCulture));
        Upsert("RollingWindow", settings.RollingWindow.ToString());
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
