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

    /// <summary>
    /// Reads legacy Stage 1 SQLite settings rows (if the old settings table still exists)
    /// and then drops the settings table so SQLite holds strictly telemetry tables.
    /// </summary>
    public Dictionary<string, string>? TryReadLegacySettingsAndDrop()
    {
        return Run(connection =>
        {
            if (!TableExists(connection, "settings"))
            {
                return null;
            }

            var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            using (var read = connection.CreateCommand())
            {
                read.CommandText = "SELECT key, value FROM settings;";
                using var reader = read.ExecuteReader();
                while (reader.Read())
                {
                    result[reader.GetString(0)] = reader.GetString(1);
                }
            }

            using (var drop = connection.CreateCommand())
            {
                drop.CommandText = "DROP TABLE settings;";
                drop.ExecuteNonQuery();
            }

            return result;
        });
    }

    /// <summary>Ensures any leftover legacy settings table is removed even if settings.json already exists.</summary>
    public void DropLegacySettingsTableIfExists()
    {
        Run(connection =>
        {
            if (!TableExists(connection, "settings"))
            {
                return;
            }

            using var drop = connection.CreateCommand();
            drop.CommandText = "DROP TABLE settings;";
            drop.ExecuteNonQuery();
        });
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
