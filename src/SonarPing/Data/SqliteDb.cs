using Microsoft.Data.Sqlite;

namespace SonarPing.Data;

public sealed class SqliteDb : IDisposable
{
    private readonly string _connectionString;
    private readonly object _gate = new();
    private SqliteConnection? _connection;

    public SqliteDb()
    {
        var folder = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "SonarPing");
        Directory.CreateDirectory(folder);
        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = Path.Combine(folder, "sonarping.db"),
            Mode = SqliteOpenMode.ReadWriteCreate,
            Cache = SqliteCacheMode.Shared
        }.ToString();
    }

    /// <summary>
    /// Runs work on the shared connection under a lock. SqliteConnection is not
    /// safe for concurrent use from the ping background thread and the UI thread.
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
            using var cmd = connection.CreateCommand();
            cmd.CommandText =
                """
                PRAGMA journal_mode=WAL;
                PRAGMA foreign_keys=ON;

                CREATE TABLE IF NOT EXISTS settings (
                    key   TEXT PRIMARY KEY NOT NULL,
                    value TEXT NOT NULL
                );

                CREATE TABLE IF NOT EXISTS ping_samples (
                    id            INTEGER PRIMARY KEY AUTOINCREMENT,
                    timestamp_utc TEXT    NOT NULL,
                    host          TEXT    NOT NULL,
                    success       INTEGER NOT NULL,
                    rtt_ms        INTEGER NULL,
                    status_text   TEXT    NOT NULL
                );

                CREATE TABLE IF NOT EXISTS ping_events (
                    id            INTEGER PRIMARY KEY AUTOINCREMENT,
                    timestamp_utc TEXT    NOT NULL,
                    severity      TEXT    NOT NULL,
                    kind          TEXT    NOT NULL,
                    message       TEXT    NOT NULL,
                    sample_id     INTEGER NULL,
                    FOREIGN KEY (sample_id) REFERENCES ping_samples(id)
                );

                CREATE INDEX IF NOT EXISTS ix_ping_samples_timestamp
                    ON ping_samples(timestamp_utc);

                CREATE INDEX IF NOT EXISTS ix_ping_events_timestamp_severity
                    ON ping_events(timestamp_utc, severity);
                """;
            cmd.ExecuteNonQuery();
        });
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
