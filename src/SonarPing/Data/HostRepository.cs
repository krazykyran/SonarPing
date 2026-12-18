using Microsoft.Data.Sqlite;
using SonarPing.Models;

namespace SonarPing.Data;

/// <summary>Persists <see cref="HostConfig"/> rows in the SQLite <c>hosts</c> table.</summary>
public sealed class HostRepository
{
    private readonly SqliteDb _db;

    public HostRepository(SqliteDb db) => _db = db;

    public IReadOnlyList<HostConfig> GetAll()
    {
        return _db.Run(connection =>
        {
            using var cmd = connection.CreateCommand();
            cmd.CommandText =
                """
                SELECT
                    id, sort_order, display_name, address, probe_type, port,
                    query_name, dns_record_type, snmp_community, snmp_oid,
                    http_method, http_expected_status_min, http_expected_status_max, http_ignore_tls_errors,
                    grpc_mode, grpc_method, grpc_service_name, grpc_use_tls, grpc_ignore_tls_errors,
                    interval_seconds, timeout_ms, warning_threshold_ms, show_warning_threshold_line,
                    is_enabled, is_charted
                FROM hosts
                ORDER BY sort_order ASC, display_name COLLATE NOCASE ASC;
                """;

            var list = new List<HostConfig>();
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                list.Add(ReadHost(reader));
            }

            return list;
        });
    }

    public void ReplaceAll(IReadOnlyList<HostConfig> hosts)
    {
        _db.Run(connection =>
        {
            using var tx = connection.BeginTransaction();
            using (var clear = connection.CreateCommand())
            {
                clear.Transaction = tx;
                clear.CommandText = "DELETE FROM hosts;";
                clear.ExecuteNonQuery();
            }

            for (var i = 0; i < hosts.Count; i++)
            {
                InsertUnlocked(connection, tx, hosts[i], i);
            }

            tx.Commit();
        });
    }

    private static void InsertUnlocked(
        SqliteConnection connection,
        SqliteTransaction tx,
        HostConfig host,
        int sortOrder)
    {
        using var cmd = connection.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText =
            """
            INSERT INTO hosts(
                id, sort_order, display_name, address, probe_type, port,
                query_name, dns_record_type, snmp_community, snmp_oid,
                http_method, http_expected_status_min, http_expected_status_max, http_ignore_tls_errors,
                grpc_mode, grpc_method, grpc_service_name, grpc_use_tls, grpc_ignore_tls_errors,
                interval_seconds, timeout_ms, warning_threshold_ms, show_warning_threshold_line,
                is_enabled, is_charted)
            VALUES(
                $id, $sort, $name, $addr, $probe, $port,
                $qname, $dns, $comm, $oid,
                $hm, $hmin, $hmax, $htls,
                $gmode, $gmethod, $gsvc, $gtls, $gtlsIgn,
                $interval, $timeout, $warn, $showWarn,
                $enabled, $charted);
            """;
        cmd.Parameters.AddWithValue("$id", host.Id.ToString("D"));
        cmd.Parameters.AddWithValue("$sort", sortOrder);
        cmd.Parameters.AddWithValue("$name", host.DisplayName);
        cmd.Parameters.AddWithValue("$addr", host.Address);
        cmd.Parameters.AddWithValue("$probe", host.ProbeType.ToString());
        cmd.Parameters.AddWithValue("$port", (object?)host.Port ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$qname", (object?)host.QueryName ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$dns", (object?)host.DnsRecordType ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$comm", (object?)host.SnmpCommunity ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$oid", (object?)host.SnmpOid ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$hm", (object?)host.HttpMethod ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$hmin", (object?)host.HttpExpectedStatusMin ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$hmax", (object?)host.HttpExpectedStatusMax ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$htls", host.HttpIgnoreTlsErrors is null ? DBNull.Value : host.HttpIgnoreTlsErrors.Value ? 1 : 0);
        cmd.Parameters.AddWithValue("$gmode", (object?)host.GrpcMode ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$gmethod", (object?)host.GrpcMethod ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$gsvc", (object?)host.GrpcServiceName ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$gtls", host.GrpcUseTls is null ? DBNull.Value : host.GrpcUseTls.Value ? 1 : 0);
        cmd.Parameters.AddWithValue("$gtlsIgn", host.GrpcIgnoreTlsErrors is null ? DBNull.Value : host.GrpcIgnoreTlsErrors.Value ? 1 : 0);
        cmd.Parameters.AddWithValue("$interval", host.IntervalSeconds);
        cmd.Parameters.AddWithValue("$timeout", host.TimeoutMs);
        cmd.Parameters.AddWithValue("$warn", host.WarningThresholdMs);
        cmd.Parameters.AddWithValue("$showWarn", host.ShowWarningThresholdLine ? 1 : 0);
        cmd.Parameters.AddWithValue("$enabled", host.IsEnabled ? 1 : 0);
        cmd.Parameters.AddWithValue("$charted", host.IsCharted ? 1 : 0);
        cmd.ExecuteNonQuery();
    }

    private static HostConfig ReadHost(SqliteDataReader reader)
    {
        var probeText = reader.GetString(4);
        if (!Enum.TryParse<ProbeType>(probeText, ignoreCase: true, out var probeType))
        {
            probeType = ProbeType.Icmp;
        }

        return new HostConfig
        {
            Id = Guid.TryParse(reader.GetString(0), out var id) ? id : Guid.NewGuid(),
            DisplayName = reader.GetString(2),
            Address = reader.GetString(3),
            ProbeType = probeType,
            Port = reader.IsDBNull(5) ? null : reader.GetInt32(5),
            QueryName = reader.IsDBNull(6) ? null : reader.GetString(6),
            DnsRecordType = reader.IsDBNull(7) ? null : reader.GetString(7),
            SnmpCommunity = reader.IsDBNull(8) ? null : reader.GetString(8),
            SnmpOid = reader.IsDBNull(9) ? null : reader.GetString(9),
            HttpMethod = reader.IsDBNull(10) ? null : reader.GetString(10),
            HttpExpectedStatusMin = reader.IsDBNull(11) ? null : reader.GetInt32(11),
            HttpExpectedStatusMax = reader.IsDBNull(12) ? null : reader.GetInt32(12),
            HttpIgnoreTlsErrors = reader.IsDBNull(13) ? null : reader.GetInt64(13) != 0,
            GrpcMode = reader.IsDBNull(14) ? null : reader.GetString(14),
            GrpcMethod = reader.IsDBNull(15) ? null : reader.GetString(15),
            GrpcServiceName = reader.IsDBNull(16) ? null : reader.GetString(16),
            GrpcUseTls = reader.IsDBNull(17) ? null : reader.GetInt64(17) != 0,
            GrpcIgnoreTlsErrors = reader.IsDBNull(18) ? null : reader.GetInt64(18) != 0,
            IntervalSeconds = reader.GetInt32(19),
            TimeoutMs = reader.GetInt32(20),
            WarningThresholdMs = reader.GetInt32(21),
            ShowWarningThresholdLine = reader.GetInt64(22) != 0,
            IsEnabled = reader.GetInt64(23) != 0,
            IsCharted = reader.GetInt64(24) != 0
        };
    }
}
