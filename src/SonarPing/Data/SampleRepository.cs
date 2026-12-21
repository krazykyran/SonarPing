using System.Globalization;
using System.Text;
using Microsoft.Data.Sqlite;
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
                    INSERT INTO ping_samples(timestamp_utc, host_id, host, probe_type, resolved_ip, success, rtt_ms, status_text)
                    VALUES ($ts, $hostId, $host, $probeType, $resolvedIp, $success, $rtt, $status);
                    """;
                cmd.Parameters.AddWithValue("$ts", sample.TimestampUtc.UtcDateTime.ToString("o"));
                cmd.Parameters.AddWithValue("$hostId", sample.HostId);
                cmd.Parameters.AddWithValue("$host", sample.Host);
                cmd.Parameters.AddWithValue("$probeType", sample.ProbeType.ToString());
                cmd.Parameters.AddWithValue("$resolvedIp", string.IsNullOrWhiteSpace(sample.ResolvedIp) ? DBNull.Value : sample.ResolvedIp);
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

    public IReadOnlyList<PingSample> GetInRange(string hostId, DateTimeOffset fromUtc, DateTimeOffset toUtc)
    {
        return _db.Run(connection =>
        {
            using var cmd = connection.CreateCommand();
            cmd.CommandText =
                """
                SELECT id, timestamp_utc, host_id, host, probe_type, resolved_ip, success, rtt_ms, status_text
                FROM ping_samples
                WHERE host_id = $hostId AND timestamp_utc >= $from AND timestamp_utc <= $to
                ORDER BY timestamp_utc ASC;
                """;
            cmd.Parameters.AddWithValue("$hostId", hostId);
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

    public List<ChartPoint> GetChartPoints(
        string hostId,
        DateTimeOffset fromUtc,
        DateTimeOffset toUtc,
        bool fromExclusive = false)
    {
        return _db.Run(connection =>
        {
            using var cmd = connection.CreateCommand();
            var fromOperator = fromExclusive ? ">" : ">=";
            cmd.CommandText =
                $"""
                SELECT timestamp_utc, success, rtt_ms
                FROM ping_samples
                WHERE host_id = $hostId AND timestamp_utc {fromOperator} $from AND timestamp_utc <= $to
                ORDER BY timestamp_utc ASC;
                """;
            cmd.Parameters.AddWithValue("$hostId", hostId);
            cmd.Parameters.AddWithValue("$from", fromUtc.UtcDateTime.ToString("o"));
            cmd.Parameters.AddWithValue("$to", toUtc.UtcDateTime.ToString("o"));

            var list = new List<ChartPoint>();
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                list.Add(new ChartPoint(
                    DateTimeOffset.Parse(reader.GetString(0), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind),
                    reader.GetInt64(1) == 1,
                    reader.IsDBNull(2) ? null : reader.GetInt64(2)));
            }

            return list;
        });
    }

    public IReadOnlyList<PingSample> GetInRangeForHosts(
        IReadOnlyList<string> hostIds,
        DateTimeOffset fromUtc,
        DateTimeOffset toUtc)
    {
        if (hostIds.Count == 0)
        {
            return Array.Empty<PingSample>();
        }

        return _db.Run(connection =>
        {
            using var cmd = connection.CreateCommand();
            var placeholders = new StringBuilder();
            for (var i = 0; i < hostIds.Count; i++)
            {
                if (i > 0)
                {
                    placeholders.Append(", ");
                }

                var paramName = $"$h{i}";
                placeholders.Append(paramName);
                cmd.Parameters.AddWithValue(paramName, hostIds[i]);
            }

            cmd.CommandText =
                $"""
                SELECT id, timestamp_utc, host_id, host, probe_type, resolved_ip, success, rtt_ms, status_text
                FROM ping_samples
                WHERE host_id IN ({placeholders}) AND timestamp_utc >= $from AND timestamp_utc <= $to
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

    public IReadOnlyList<PingSample> GetRecentForHost(string hostId, DateTimeOffset sinceUtc, int limit = 240)
    {
        return _db.Run(connection =>
        {
            using var cmd = connection.CreateCommand();
            cmd.CommandText =
                """
                SELECT id, timestamp_utc, host_id, host, probe_type, resolved_ip, success, rtt_ms, status_text
                FROM ping_samples
                WHERE host_id = $hostId AND timestamp_utc >= $since
                ORDER BY timestamp_utc DESC
                LIMIT $limit;
                """;
            cmd.Parameters.AddWithValue("$hostId", hostId);
            cmd.Parameters.AddWithValue("$since", sinceUtc.UtcDateTime.ToString("o"));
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

    public int CountForHost(string hostId)
    {
        return _db.Run(connection =>
        {
            using var cmd = connection.CreateCommand();
            cmd.CommandText = "SELECT COUNT(*) FROM ping_samples WHERE host_id = $hostId;";
            cmd.Parameters.AddWithValue("$hostId", hostId);
            return Convert.ToInt32(cmd.ExecuteScalar() ?? 0);
        });
    }

    public int DeleteForHost(string hostId)
    {
        return _db.Run(connection =>
        {
            using var cmd = connection.CreateCommand();
            cmd.CommandText = "DELETE FROM ping_samples WHERE host_id = $hostId;";
            cmd.Parameters.AddWithValue("$hostId", hostId);
            return cmd.ExecuteNonQuery();
        });
    }

    /// <summary>
    /// Links any Stage 1 samples that have an empty host_id to the migrated initial host.
    /// </summary>
    public void BackfillLegacyHostId(string hostId)
    {
        _db.Run(connection =>
        {
            using var cmd = connection.CreateCommand();
            cmd.CommandText =
                """
                UPDATE ping_samples
                SET host_id = $hostId
                WHERE host_id = '';

                UPDATE diagnostics
                SET host_id = $hostId
                WHERE (host_id IS NULL OR host_id = '') AND hostname <> 'App';
                """;
            cmd.Parameters.AddWithValue("$hostId", hostId);
            cmd.ExecuteNonQuery();
        });
    }

    private static PingSample ReadSample(SqliteDataReader reader)
    {
        var probeStr = reader.GetString(4);
        var probeType = Enum.TryParse<ProbeType>(probeStr, ignoreCase: true, out var parsed)
            ? parsed
            : ProbeType.Icmp;

        return new PingSample
        {
            Id = reader.GetInt64(0),
            TimestampUtc = DateTimeOffset.Parse(reader.GetString(1), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind),
            HostId = reader.GetString(2),
            Host = reader.GetString(3),
            ProbeType = probeType,
            ResolvedIp = reader.IsDBNull(5) ? null : reader.GetString(5),
            Success = reader.GetInt64(6) == 1,
            RttMs = reader.IsDBNull(7) ? null : reader.GetInt64(7),
            StatusText = reader.GetString(8)
        };
    }
}
