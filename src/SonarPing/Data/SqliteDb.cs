using Microsoft.Data.Sqlite;

namespace SonarPing.Data;

public sealed class SqliteDb : IDisposable
{
    private readonly string _connectionString;
    private readonly object _gate = new();
    private SqliteConnection? _connection;

    public string DataFolder { get; }
    public string DatabaseFilePath { get; }

    public SqliteDb()
    {
        DataFolder = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "SonarPing");
        Directory.CreateDirectory(DataFolder);
        DatabaseFilePath = Path.Combine(DataFolder, "sonarping.db");
        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = DatabaseFilePath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Cache = SqliteCacheMode.Shared
        }.ToString();
    }

    public long GetDatabaseSizeBytes()
    {
        try
        {
            long total = 0;
            if (File.Exists(DatabaseFilePath))
            {
                total += new FileInfo(DatabaseFilePath).Length;
            }

            var wal = DatabaseFilePath + "-wal";
            if (File.Exists(wal))
            {
                total += new FileInfo(wal).Length;
            }

            return total;
        }
        catch
        {
            return 0;
        }
    }

    /// <summary>
    /// Runs work on the shared connection under a lock. SqliteConnection is not
    /// safe for concurrent use across background probe loops and the UI thread.
    /// </summary>
    public void Run(Action<SqliteConnection> action)
    {
        lock (_gate)
        {
            action(GetConnectionUnlocked());
        }
    }

    public T Run<T>(Func<SqliteConnection, T> func)
    {
        lock (_gate)
        {
            return func(GetConnectionUnlocked());
        }
    }

    private SqliteConnection GetConnectionUnlocked()
    {
        if (_connection is { State: System.Data.ConnectionState.Open })
        {
            return _connection;
        }

        _connection?.Dispose();
        _connection = new SqliteConnection(_connectionString);
        _connection.Open();
        return _connection;
    }

    public void Initialize()
    {
        Run(connection =>
        {
            using (var pragma = connection.CreateCommand())
            {
                pragma.CommandText =
                    """
                    PRAGMA journal_mode=WAL;
                    PRAGMA foreign_keys=ON;
                    """;
                pragma.ExecuteNonQuery();
            }

            // Ensure v2 ping_samples table exists.
            using (var cmd = connection.CreateCommand())
            {
                cmd.CommandText =
                    """
                    CREATE TABLE IF NOT EXISTS ping_samples (
                        id            INTEGER PRIMARY KEY AUTOINCREMENT,
                        timestamp_utc TEXT    NOT NULL,
                        host_id       TEXT    NOT NULL DEFAULT '',
                        host          TEXT    NOT NULL,
                        probe_type    TEXT    NOT NULL DEFAULT 'Icmp',
                        resolved_ip   TEXT    NULL,
                        success       INTEGER NOT NULL,
                        rtt_ms        INTEGER NULL,
                        status_text   TEXT    NOT NULL
                    );
                    """;
                cmd.ExecuteNonQuery();
            }

            // Migrate Stage 1 ping_samples columns idempotently.
            EnsureColumn(connection, "ping_samples", "host_id", "TEXT NOT NULL DEFAULT ''");
            EnsureColumn(connection, "ping_samples", "probe_type", "TEXT NOT NULL DEFAULT 'Icmp'");
            EnsureColumn(connection, "ping_samples", "resolved_ip", "TEXT NULL");

            // Ensure v2 diagnostics table exists (replaces ping_events).
            using (var cmd = connection.CreateCommand())
            {
                cmd.CommandText =
                    """
                    CREATE TABLE IF NOT EXISTS diagnostics (
                        id            INTEGER PRIMARY KEY AUTOINCREMENT,
                        timestamp_utc TEXT    NOT NULL,
                        severity      TEXT    NOT NULL,
                        kind          TEXT    NOT NULL,
                        host_id       TEXT    NULL,
                        hostname      TEXT    NOT NULL DEFAULT 'App',
                        message       TEXT    NOT NULL,
                        sample_id     INTEGER NULL
                    );
                    """;
                cmd.ExecuteNonQuery();
            }

            // Migrate legacy ping_events -> diagnostics and drop ping_events.
            if (TableExists(connection, "ping_events"))
            {
                using var migrate = connection.CreateCommand();
                migrate.CommandText =
                    """
                    INSERT INTO diagnostics(timestamp_utc, severity, kind, host_id, hostname, message, sample_id)
                    SELECT
                        e.timestamp_utc,
                        CASE e.severity WHEN 'Critical' THEN 'Error' ELSE e.severity END,
                        e.kind,
                        s.host_id,
                        COALESCE(s.host, 'App'),
                        e.message,
                        e.sample_id
                    FROM ping_events e
                    LEFT JOIN ping_samples s ON s.id = e.sample_id;

                    DROP TABLE ping_events;
                    """;
                migrate.ExecuteNonQuery();
            }

            // App settings as true key/value pairs (scalars only — hosts live in `hosts`).
            using (var cmd = connection.CreateCommand())
            {
                cmd.CommandText =
                    """
                    CREATE TABLE IF NOT EXISTS settings (
                        key   TEXT PRIMARY KEY NOT NULL,
                        value TEXT NOT NULL
                    );
                    """;
                cmd.ExecuteNonQuery();
            }

            using (var cmd = connection.CreateCommand())
            {
                cmd.CommandText =
                    """
                    CREATE TABLE IF NOT EXISTS hosts (
                        id                          TEXT    PRIMARY KEY NOT NULL,
                        sort_order                  INTEGER NOT NULL DEFAULT 0,
                        display_name                TEXT    NOT NULL,
                        address                     TEXT    NOT NULL,
                        probe_type                  TEXT    NOT NULL,
                        port                        INTEGER NULL,
                        query_name                  TEXT    NULL,
                        dns_record_type             TEXT    NULL,
                        snmp_community              TEXT    NULL,
                        snmp_oid                    TEXT    NULL,
                        http_method                 TEXT    NULL,
                        http_expected_status_min    INTEGER NULL,
                        http_expected_status_max    INTEGER NULL,
                        http_ignore_tls_errors      INTEGER NULL,
                        grpc_mode                   TEXT    NULL,
                        grpc_method                 TEXT    NULL,
                        grpc_service_name           TEXT    NULL,
                        grpc_use_tls                INTEGER NULL,
                        grpc_ignore_tls_errors      INTEGER NULL,
                        interval_seconds            INTEGER NOT NULL,
                        timeout_ms                  INTEGER NOT NULL,
                        warning_threshold_ms        INTEGER NOT NULL,
                        show_warning_threshold_line INTEGER NOT NULL DEFAULT 1,
                        is_enabled                  INTEGER NOT NULL DEFAULT 1,
                        is_charted                  INTEGER NOT NULL DEFAULT 1
                    );
                    """;
                cmd.ExecuteNonQuery();
            }

            // Indexes for fast multi-host & long-window (24h/7d) range queries.
            using (var idx = connection.CreateCommand())
            {
                idx.CommandText =
                    """
                    CREATE INDEX IF NOT EXISTS ix_ping_samples_host_ts
                        ON ping_samples(host_id, timestamp_utc);

                    CREATE INDEX IF NOT EXISTS ix_ping_samples_ts
                        ON ping_samples(timestamp_utc);

                    CREATE INDEX IF NOT EXISTS ix_diagnostics_ts_sev
                        ON diagnostics(timestamp_utc, severity);

                    CREATE INDEX IF NOT EXISTS ix_diagnostics_host_ts
                        ON diagnostics(host_id, timestamp_utc);
                    """;
                idx.ExecuteNonQuery();
            }
        });
    }

    public string? GetSetting(string key)
    {
        return Run(connection =>
        {
            using var cmd = connection.CreateCommand();
            cmd.CommandText = "SELECT value FROM settings WHERE key = $key LIMIT 1;";
            cmd.Parameters.AddWithValue("$key", key);
            return cmd.ExecuteScalar() as string;
        });
    }

    public void SetSetting(string key, string value)
    {
        Run(connection =>
        {
            using var cmd = connection.CreateCommand();
            cmd.CommandText =
                """
                INSERT INTO settings(key, value) VALUES($key, $value)
                ON CONFLICT(key) DO UPDATE SET value = excluded.value;
                """;
            cmd.Parameters.AddWithValue("$key", key);
            cmd.Parameters.AddWithValue("$value", value);
            cmd.ExecuteNonQuery();
        });
    }

    public void DeleteSetting(string key)
    {
        Run(connection =>
        {
            using var cmd = connection.CreateCommand();
            cmd.CommandText = "DELETE FROM settings WHERE key = $key;";
            cmd.Parameters.AddWithValue("$key", key);
            cmd.ExecuteNonQuery();
        });
    }

    public void ClearSettingsTable()
    {
        Run(connection =>
        {
            using var cmd = connection.CreateCommand();
            cmd.CommandText = "DELETE FROM settings;";
            cmd.ExecuteNonQuery();
        });
    }

    public Dictionary<string, string> GetAllSettings()
    {
        return Run(connection =>
        {
            var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            using var read = connection.CreateCommand();
            read.CommandText = "SELECT key, value FROM settings;";
            using var reader = read.ExecuteReader();
            while (reader.Read())
            {
                result[reader.GetString(0)] = reader.GetString(1);
            }

            return result;
        });
    }

    /// <summary>
    /// Reads Stage 1 key/value settings when present (legacy single-host keys like <c>Host</c>).
    /// Ignores Stage 2 blob (<c>AppSettings</c>) and profile schema v3 keys.
    /// </summary>
    public Dictionary<string, string>? TryReadStage1Settings()
    {
        var result = GetAllSettings();
        if (result.ContainsKey("AppSettings")
            || result.ContainsKey("ProfileSchema")
            || result.ContainsKey("AppTheme")
            || !result.ContainsKey("Host"))
        {
            return null;
        }

        return result;
    }

    private static bool TableExists(SqliteConnection connection, string tableName)
    {
        using var cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT 1 FROM sqlite_master WHERE type='table' AND name=$name LIMIT 1;";
        cmd.Parameters.AddWithValue("$name", tableName);
        return cmd.ExecuteScalar() is not null;
    }

    private static void EnsureColumn(SqliteConnection connection, string table, string column, string definition)
    {
        using (var check = connection.CreateCommand())
        {
            check.CommandText = $"PRAGMA table_info({table});";
            using var reader = check.ExecuteReader();
            while (reader.Read())
            {
                if (string.Equals(reader.GetString(1), column, StringComparison.OrdinalIgnoreCase))
                {
                    return;
                }
            }
        }

        using var alter = connection.CreateCommand();
        alter.CommandText = $"ALTER TABLE {table} ADD COLUMN {column} {definition};";
        alter.ExecuteNonQuery();
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _connection?.Dispose();
            _connection = null;
        }
    }
}
