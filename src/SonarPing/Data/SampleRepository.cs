using SonarPing.Models;

namespace SonarPing.Data;

public sealed class SampleRepository
{
    private readonly SqliteDb _db;

    public SampleRepository(SqliteDb db) => _db = db;

    public long Insert(PingSample sample)
    {
        return _db.Run(connection =>
        {
            using (var cmd = connection.CreateCommand())
            {
                cmd.CommandText =
                    """
                    INSERT INTO ping_samples(timestamp_utc, host, success, rtt_ms, status_text)
                    VALUES ($ts, $host, $success, $rtt, $status);
                    """;
                cmd.Parameters.AddWithValue("$ts", sample.TimestampUtc.UtcDateTime.ToString("o"));
                cmd.Parameters.AddWithValue("$host", sample.Host);
                cmd.Parameters.AddWithValue("$success", sample.Success ? 1 : 0);
                cmd.Parameters.AddWithValue("$rtt", sample.RttMs is null ? DBNull.Value : sample.RttMs.Value);
                cmd.Parameters.AddWithValue("$status", sample.StatusText);
                cmd.ExecuteNonQuery();
            }

            using var idCmd = connection.CreateCommand();
            idCmd.CommandText = "SELECT last_insert_rowid();";
            var id = (long)(idCmd.ExecuteScalar() ?? 0L);
            sample.Id = id;
            return id;
        });
    }

    public IReadOnlyList<PingSample> GetInRange(DateTimeOffset fromUtc, DateTimeOffset toUtc)
    {
        return _db.Run(connection =>
        {
            using var cmd = connection.CreateCommand();
            cmd.CommandText =
                """
                SELECT id, timestamp_utc, host, success, rtt_ms, status_text
                FROM ping_samples
                WHERE timestamp_utc >= $from AND timestamp_utc <= $to
                ORDER BY timestamp_utc ASC;
                """;
            cmd.Parameters.AddWithValue("$from", fromUtc.UtcDateTime.ToString("o"));
            cmd.Parameters.AddWithValue("$to", toUtc.UtcDateTime.ToString("o"));

            var list = new List<PingSample>();
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                list.Add(ReadSample(reader));
            }

            return list;
        });
    }

    public IReadOnlyList<PingSample> GetRecent(int limit)
    {
        return _db.Run(connection =>
        {
            using var cmd = connection.CreateCommand();
            cmd.CommandText =
                """
                SELECT id, timestamp_utc, host, success, rtt_ms, status_text
                FROM ping_samples
                ORDER BY timestamp_utc DESC
                LIMIT $limit;
                """;
            cmd.Parameters.AddWithValue("$limit", limit);

            var list = new List<PingSample>();
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                list.Add(ReadSample(reader));
            }

            list.Reverse();
            return list;
        });
    }

    private static PingSample ReadSample(Microsoft.Data.Sqlite.SqliteDataReader reader)
    {
        return new PingSample
        {
            Id = reader.GetInt64(0),
            TimestampUtc = DateTimeOffset.Parse(reader.GetString(1), null, System.Globalization.DateTimeStyles.RoundtripKind),
            Host = reader.GetString(2),
            Success = reader.GetInt64(3) == 1,
            RttMs = reader.IsDBNull(4) ? null : reader.GetInt64(4),
            StatusText = reader.GetString(5)
        };
    }
}
