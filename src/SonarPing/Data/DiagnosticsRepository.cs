using System.Globalization;
using Microsoft.Data.Sqlite;
using SonarPing.Models;

namespace SonarPing.Data;

public sealed class DiagnosticsRepository
{
    private readonly SqliteDb _db;

    public DiagnosticsRepository(SqliteDb db) => _db = db;

    public long Insert(DiagnosticEntry entry)
    {
        return _db.Run(connection =>
        {
            using (var cmd = connection.CreateCommand())
            {
                cmd.CommandText =
                    """
                    INSERT INTO diagnostics(timestamp_utc, severity, kind, host_id, hostname, message, sample_id)
                    VALUES ($ts, $severity, $kind, $hostId, $hostname, $message, $sampleId);
                    """;
                cmd.Parameters.AddWithValue("$ts", entry.Timestamp.UtcDateTime.ToString("o"));
                cmd.Parameters.AddWithValue("$severity", entry.Severity.ToString());
                cmd.Parameters.AddWithValue("$kind", entry.Kind.ToString());
                cmd.Parameters.AddWithValue("$hostId", string.IsNullOrWhiteSpace(entry.HostId) ? DBNull.Value : entry.HostId);
                cmd.Parameters.AddWithValue("$hostname", string.IsNullOrWhiteSpace(entry.Hostname) ? "App" : entry.Hostname);
                cmd.Parameters.AddWithValue("$message", entry.Message);
                cmd.Parameters.AddWithValue("$sampleId", entry.SampleId is null ? DBNull.Value : entry.SampleId.Value);
                cmd.ExecuteNonQuery();
            }

            using var idCmd = connection.CreateCommand();
            idCmd.CommandText = "SELECT last_insert_rowid();";
            var id = (long)(idCmd.ExecuteScalar() ?? 0L);
            entry.Id = id;
            return id;
        });
    }

    public IReadOnlyList<DiagnosticEntry> GetRecent(int limit = 200)
    {
        return _db.Run(connection =>
        {
            using var cmd = connection.CreateCommand();
            cmd.CommandText =
                """
                SELECT id, timestamp_utc, severity, kind, host_id, hostname, message, sample_id
                FROM diagnostics
                ORDER BY timestamp_utc DESC, id DESC
                LIMIT $limit;
                """;
            cmd.Parameters.AddWithValue("$limit", limit);

            var list = new List<DiagnosticEntry>();
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                list.Add(ReadEntry(reader));
            }

            list.Reverse();
            return list;
        });
    }

    public IReadOnlyList<DiagnosticEntry> GetInRange(string hostId, DateTimeOffset fromUtc, DateTimeOffset toUtc)
    {
        return _db.Run(connection =>
        {
            using var cmd = connection.CreateCommand();
            cmd.CommandText =
                """
                SELECT id, timestamp_utc, severity, kind, host_id, hostname, message, sample_id
                FROM diagnostics
                WHERE host_id = $hostId AND timestamp_utc >= $from AND timestamp_utc <= $to
                ORDER BY timestamp_utc ASC;
                """;
            cmd.Parameters.AddWithValue("$hostId", hostId);
            cmd.Parameters.AddWithValue("$from", fromUtc.UtcDateTime.ToString("o"));
            cmd.Parameters.AddWithValue("$to", toUtc.UtcDateTime.ToString("o"));

            var list = new List<DiagnosticEntry>();
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                list.Add(ReadEntry(reader));
            }

            return list;
        });
    }

    public void ClearAll()
    {
        _db.Run(connection =>
        {
            using var cmd = connection.CreateCommand();
            cmd.CommandText = "DELETE FROM diagnostics;";
            cmd.ExecuteNonQuery();
        });
    }

    public int CountForHost(string hostId)
    {
        return _db.Run(connection =>
        {
            using var cmd = connection.CreateCommand();
            cmd.CommandText = "SELECT COUNT(*) FROM diagnostics WHERE host_id = $hostId;";
            cmd.Parameters.AddWithValue("$hostId", hostId);
            return Convert.ToInt32(cmd.ExecuteScalar() ?? 0);
        });
    }

    public int DeleteForHost(string hostId)
    {
        return _db.Run(connection =>
        {
            using var cmd = connection.CreateCommand();
            cmd.CommandText = "DELETE FROM diagnostics WHERE host_id = $hostId;";
            cmd.Parameters.AddWithValue("$hostId", hostId);
            return cmd.ExecuteNonQuery();
        });
    }

    private static DiagnosticEntry ReadEntry(SqliteDataReader reader)
    {
        var sevStr = reader.GetString(2);
        var severity = sevStr switch
        {
            "Critical" or "Error" => DiagnosticSeverity.Error,
            "Warning" => DiagnosticSeverity.Warning,
            _ => DiagnosticSeverity.Info
        };

        var kindStr = reader.GetString(3);
        var kind = Enum.TryParse<DiagnosticKind>(kindStr, ignoreCase: true, out var parsedKind)
            ? parsedKind
            : DiagnosticKind.System;

        return new DiagnosticEntry
        {
            Id = reader.GetInt64(0),
            Timestamp = DateTimeOffset.Parse(reader.GetString(1), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind),
            Severity = severity,
            Kind = kind,
            HostId = reader.IsDBNull(4) ? null : reader.GetString(4),
            Hostname = reader.IsDBNull(5) ? "App" : reader.GetString(5),
            Message = reader.GetString(6),
            SampleId = reader.IsDBNull(7) ? null : reader.GetInt64(7)
        };
    }
}
