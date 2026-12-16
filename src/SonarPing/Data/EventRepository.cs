using SonarPing.Models;

namespace SonarPing.Data;

public sealed class EventRepository
{
    private readonly SqliteDb _db;

    public EventRepository(SqliteDb db) => _db = db;

    public long Insert(PingEvent evt)
    {
        return _db.Run(connection =>
        {
            using (var cmd = connection.CreateCommand())
            {
                cmd.CommandText =
                    """
                    INSERT INTO ping_events(timestamp_utc, severity, kind, message, sample_id)
                    VALUES ($ts, $severity, $kind, $message, $sampleId);
                    """;
                cmd.Parameters.AddWithValue("$ts", evt.TimestampUtc.UtcDateTime.ToString("o"));
                cmd.Parameters.AddWithValue("$severity", evt.Severity.ToString());
                cmd.Parameters.AddWithValue("$kind", evt.Kind.ToString());
                cmd.Parameters.AddWithValue("$message", evt.Message);
                cmd.Parameters.AddWithValue("$sampleId", evt.SampleId is null ? DBNull.Value : evt.SampleId.Value);
                cmd.ExecuteNonQuery();
            }

            using var idCmd = connection.CreateCommand();
            idCmd.CommandText = "SELECT last_insert_rowid();";
            var id = (long)(idCmd.ExecuteScalar() ?? 0L);
            evt.Id = id;
            return id;
        });
    }

    public PingEvent? FindPrevious(EventSeverity severity, DateTimeOffset beforeUtc)
    {
        return _db.Run(connection =>
        {
            using var cmd = connection.CreateCommand();
            cmd.CommandText =
                """
                SELECT id, timestamp_utc, severity, kind, message, sample_id
                FROM ping_events
                WHERE severity = $severity AND timestamp_utc < $before
                ORDER BY timestamp_utc DESC
                LIMIT 1;
                """;
            cmd.Parameters.AddWithValue("$severity", severity.ToString());
            cmd.Parameters.AddWithValue("$before", beforeUtc.UtcDateTime.ToString("o"));
            return ReadOne(cmd);
        });
    }

    public PingEvent? FindNext(EventSeverity severity, DateTimeOffset afterUtc)
    {
        return _db.Run(connection =>
        {
            using var cmd = connection.CreateCommand();
            cmd.CommandText =
                """
                SELECT id, timestamp_utc, severity, kind, message, sample_id
                FROM ping_events
                WHERE severity = $severity AND timestamp_utc > $after
                ORDER BY timestamp_utc ASC
                LIMIT 1;
                """;
            cmd.Parameters.AddWithValue("$severity", severity.ToString());
            cmd.Parameters.AddWithValue("$after", afterUtc.UtcDateTime.ToString("o"));
            return ReadOne(cmd);
        });
    }

    public IReadOnlyList<PingEvent> GetInRange(DateTimeOffset fromUtc, DateTimeOffset toUtc)
    {
        return _db.Run(connection =>
        {
            using var cmd = connection.CreateCommand();
            cmd.CommandText =
                """
                SELECT id, timestamp_utc, severity, kind, message, sample_id
                FROM ping_events
                WHERE timestamp_utc >= $from AND timestamp_utc <= $to
                ORDER BY timestamp_utc ASC;
                """;
            cmd.Parameters.AddWithValue("$from", fromUtc.UtcDateTime.ToString("o"));
            cmd.Parameters.AddWithValue("$to", toUtc.UtcDateTime.ToString("o"));

            var list = new List<PingEvent>();
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                list.Add(ReadEvent(reader));
            }

            return list;
        });
    }

    private static PingEvent? ReadOne(Microsoft.Data.Sqlite.SqliteCommand cmd)
    {
        using var reader = cmd.ExecuteReader();
        return reader.Read() ? ReadEvent(reader) : null;
    }

    private static PingEvent ReadEvent(Microsoft.Data.Sqlite.SqliteDataReader reader)
    {
        return new PingEvent
        {
            Id = reader.GetInt64(0),
            TimestampUtc = DateTimeOffset.Parse(reader.GetString(1), null, System.Globalization.DateTimeStyles.RoundtripKind),
            Severity = Enum.Parse<EventSeverity>(reader.GetString(2)),
            Kind = Enum.Parse<EventKind>(reader.GetString(3)),
            Message = reader.GetString(4),
            SampleId = reader.IsDBNull(5) ? null : reader.GetInt64(5)
        };
    }
}
