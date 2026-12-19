using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace SonarPing.Services.Network;

/// <summary>Lightweight discovery probes (short timeouts) used by subnet scan.</summary>
internal static class DiscoveryProbes
{
    public static async Task<(bool Ok, long? RttMs)> TcpConnectAsync(
        IPAddress ip,
        int port,
        int timeoutMs,
        CancellationToken cancellationToken)
    {
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(Math.Max(200, timeoutMs));
        try
        {
            using var socket = new Socket(ip.AddressFamily, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
            var sw = Stopwatch.StartNew();
            await socket.ConnectAsync(new IPEndPoint(ip, port), timeoutCts.Token).ConfigureAwait(false);
            sw.Stop();
            try { socket.Shutdown(SocketShutdown.Both); } catch { /* ignore */ }
            return (true, Math.Max(0, (long)Math.Round(sw.Elapsed.TotalMilliseconds)));
        }
        catch
        {
            return (false, null);
        }
    }

    public static async Task<(bool Ok, long? RttMs)> DnsQueryAsync(
        IPAddress server,
        int timeoutMs,
        CancellationToken cancellationToken)
    {
        // Minimal DNS A query for "google.com"
        var query = BuildDnsQuery("google.com");
        return await UdpExchangeAsync(server, 53, query, timeoutMs, IsLikelyDnsResponse, cancellationToken)
            .ConfigureAwait(false);
    }

    public static async Task<(bool Ok, long? RttMs)> NtpAsync(
        IPAddress server,
        int timeoutMs,
        CancellationToken cancellationToken)
    {
        var packet = new byte[48];
        packet[0] = 0x1B; // LI=0 VN=3 Mode=3 (client)
        return await UdpExchangeAsync(server, 123, packet, timeoutMs, buf => buf.Length >= 48, cancellationToken)
            .ConfigureAwait(false);
    }

    /// <summary>
    /// SNMPv2c GET with community public. Any SNMP-looking UDP response (including agent errors /
    /// bad community style replies) counts as available; timeout does not.
    /// </summary>
    public static async Task<(bool Ok, long? RttMs)> SnmpPublicAsync(
        IPAddress target,
        int timeoutMs,
        CancellationToken cancellationToken)
    {
        var requestId = Random.Shared.Next(1, int.MaxValue);
        var packet = BuildSnmpGetPublic(requestId);
        return await UdpExchangeAsync(
                target,
                161,
                packet,
                timeoutMs,
                IsLikelySnmpResponse,
                cancellationToken)
            .ConfigureAwait(false);
    }

    public static async Task<(bool Ok, long? RttMs)> IcmpPingFallbackAsync(
        IPAddress ip,
        int timeoutMs,
        CancellationToken cancellationToken)
    {
        try
        {
            using var ping = new System.Net.NetworkInformation.Ping();
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            linked.CancelAfter(Math.Max(200, timeoutMs));
            var reply = await ping.SendPingAsync(ip, Math.Max(200, timeoutMs))
                .WaitAsync(linked.Token)
                .ConfigureAwait(false);
            if (reply.Status == System.Net.NetworkInformation.IPStatus.Success)
            {
                return (true, reply.RoundtripTime);
            }
        }
        catch
        {
            // ignore
        }

        return (false, null);
    }

    private static async Task<(bool Ok, long? RttMs)> UdpExchangeAsync(
        IPAddress ip,
        int port,
        byte[] request,
        int timeoutMs,
        Func<byte[], bool> accept,
        CancellationToken cancellationToken)
    {
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(Math.Max(200, timeoutMs));
        try
        {
            using var udp = new UdpClient(ip.AddressFamily);
            udp.Client.ReceiveTimeout = timeoutMs;
            udp.Connect(new IPEndPoint(ip, port));
            var sw = Stopwatch.StartNew();
            await udp.SendAsync(request, timeoutCts.Token).ConfigureAwait(false);
            var resp = await udp.ReceiveAsync(timeoutCts.Token).ConfigureAwait(false);
            sw.Stop();
            if (!accept(resp.Buffer))
            {
                return (false, null);
            }

            return (true, Math.Max(0, (long)Math.Round(sw.Elapsed.TotalMilliseconds)));
        }
        catch
        {
            return (false, null);
        }
    }

    private static bool IsLikelyDnsResponse(byte[] buffer) =>
        buffer.Length >= 12 && (buffer[2] & 0x80) != 0; // QR bit

    private static bool IsLikelySnmpResponse(byte[] buffer)
    {
        // SNMP message is a BER SEQUENCE (0x30). That is enough to prove an agent answered
        // (including auth/community failures encoded as SNMP PDUs).
        return buffer.Length >= 2 && buffer[0] == 0x30;
    }

    private static byte[] BuildDnsQuery(string name)
    {
        var labels = name.Split('.', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        using var ms = new MemoryStream();
        // Transaction ID
        ms.WriteByte(0x12);
        ms.WriteByte(0x34);
        // Flags: standard query
        ms.WriteByte(0x01);
        ms.WriteByte(0x00);
        // Questions = 1
        ms.WriteByte(0x00);
        ms.WriteByte(0x01);
        // Answer/Authority/Additional = 0
        ms.Write(new byte[6]);
        foreach (var label in labels)
        {
            var bytes = Encoding.ASCII.GetBytes(label);
            ms.WriteByte((byte)bytes.Length);
            ms.Write(bytes);
        }

        ms.WriteByte(0);
        // Type A
        ms.WriteByte(0x00);
        ms.WriteByte(0x01);
        // Class IN
        ms.WriteByte(0x00);
        ms.WriteByte(0x01);
        return ms.ToArray();
    }

    private static byte[] BuildSnmpGetPublic(int requestId)
    {
        // Minimal SNMPv2c GetRequest for sysUpTime.0 with community "public"
        // Reuse encoder bits inline to avoid coupling to probe internals.
        static byte[] Tlv(byte tag, byte[] value)
        {
            if (value.Length < 128)
            {
                var r = new byte[2 + value.Length];
                r[0] = tag;
                r[1] = (byte)value.Length;
                Buffer.BlockCopy(value, 0, r, 2, value.Length);
                return r;
            }

            var r2 = new byte[3 + value.Length];
            r2[0] = tag;
            r2[1] = 0x81;
            r2[2] = (byte)value.Length;
            Buffer.BlockCopy(value, 0, r2, 3, value.Length);
            return r2;
        }

        static byte[] Concat(params byte[][] parts)
        {
            var len = parts.Sum(p => p.Length);
            var r = new byte[len];
            var o = 0;
            foreach (var p in parts)
            {
                Buffer.BlockCopy(p, 0, r, o, p.Length);
                o += p.Length;
            }

            return r;
        }

        static byte[] Int(int value)
        {
            var bytes = new List<byte>();
            var v = value;
            do
            {
                bytes.Insert(0, (byte)(v & 0xFF));
                v >>= 8;
            } while (v != 0);

            if ((bytes[0] & 0x80) != 0)
            {
                bytes.Insert(0, 0);
            }

            return Tlv(0x02, bytes.ToArray());
        }

        // OID 1.3.6.1.2.1.1.3.0
        byte[] oid =
        [
            0x06, 0x08,
            0x2B, 0x06, 0x01, 0x02, 0x01, 0x01, 0x03, 0x00
        ];
        var nullV = new byte[] { 0x05, 0x00 };
        var varBind = Tlv(0x30, Concat(oid, nullV));
        var varBindList = Tlv(0x30, varBind);
        var pdu = Tlv(0xA0, Concat(Int(requestId), Int(0), Int(0), varBindList));
        var version = Int(1); // SNMPv2c
        var community = Tlv(0x04, Encoding.ASCII.GetBytes("public"));
        return Tlv(0x30, Concat(version, community, pdu));
    }
}
