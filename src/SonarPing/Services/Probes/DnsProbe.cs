using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using SonarPing.Models;

namespace SonarPing.Services.Probes;

/// <summary>
/// Raw UDP DNS query probe (port 53 by default). Sends a real RFC 1035 packet directly
/// to the target DNS server to bypass the OS resolver cache and measure true RTT.
/// </summary>
public sealed class DnsProbe : IProbe
{
    public ProbeType Type => ProbeType.Dns;

    public async Task<ProbeResult> ExecuteAsync(HostConfig target, CancellationToken cancellationToken)
    {
        var port = target.EffectivePort > 0 ? target.EffectivePort : 53;
        var queryName = string.IsNullOrWhiteSpace(target.QueryName) ? "example.com" : target.QueryName.Trim();
        var recordType = string.Equals(target.DnsRecordType, "AAAA", StringComparison.OrdinalIgnoreCase)
            ? (ushort)28
            : (ushort)1;
        var recordLabel = recordType == 28 ? "AAAA" : "A";

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(Math.Max(250, target.TimeoutMs));

        var (resolvedIp, resolveError) = await ProbeHelpers.ResolveAddressAsync(target.Address, timeoutCts.Token)
            .ConfigureAwait(false);

        if (resolvedIp is null)
        {
            return new ProbeResult
            {
                TimestampUtc = DateTimeOffset.UtcNow,
                Success = false,
                StatusText = resolveError ?? $"Unable to resolve DNS server {target.Address}."
            };
        }

        var ipText = resolvedIp.ToString();
        try
        {
            var txId = (ushort)Random.Shared.Next(1, ushort.MaxValue);
            var packet = BuildDnsQuery(txId, queryName, recordType);
            var endpoint = new IPEndPoint(resolvedIp, port);

            using var udp = new UdpClient(resolvedIp.AddressFamily);
            udp.Connect(endpoint);

            var sw = Stopwatch.StartNew();
            await udp.SendAsync(packet, timeoutCts.Token).ConfigureAwait(false);
            var response = await udp.ReceiveAsync(timeoutCts.Token).ConfigureAwait(false);
            sw.Stop();

            var bytes = response.Buffer;
            if (bytes.Length < 12)
            {
                return new ProbeResult
                {
                    TimestampUtc = DateTimeOffset.UtcNow,
                    Success = false,
                    ResolvedIp = ipText,
                    StatusText = "DNS response truncated (< 12 bytes)."
                };
            }

            var respTxId = (ushort)((bytes[0] << 8) | bytes[1]);
            var flags = (ushort)((bytes[2] << 8) | bytes[3]);
            var isResponse = (flags & 0x8000) != 0;
            var rcode = flags & 0x000F;
            var anCount = (ushort)((bytes[6] << 8) | bytes[7]);
            var rtt = Math.Max(0, (long)Math.Round(sw.Elapsed.TotalMilliseconds));

            if (!isResponse || respTxId != txId)
            {
                return new ProbeResult
                {
                    TimestampUtc = DateTimeOffset.UtcNow,
                    Success = false,
                    ResolvedIp = ipText,
                    StatusText = "DNS response transaction ID mismatch."
                };
            }

            if (rcode != 0)
            {
                return new ProbeResult
                {
                    TimestampUtc = DateTimeOffset.UtcNow,
                    Success = false,
                    ResolvedIp = ipText,
                    StatusText = $"DNS {recordLabel} {queryName} failed: RCODE={FormatRcode(rcode)}"
                };
            }

            return new ProbeResult
            {
                TimestampUtc = DateTimeOffset.UtcNow,
                Success = true,
                RttMs = rtt,
                ResolvedIp = ipText,
                StatusText = $"DNS {recordLabel} {queryName} ({anCount} ans): time={rtt}ms"
            };
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return new ProbeResult
            {
                TimestampUtc = DateTimeOffset.UtcNow,
                Success = false,
                ResolvedIp = ipText,
                StatusText = $"DNS query to {ipText}:{port} timed out."
            };
        }
        catch (Exception ex)
        {
            return new ProbeResult
            {
                TimestampUtc = DateTimeOffset.UtcNow,
                Success = false,
                ResolvedIp = ipText,
                StatusText = $"DNS error: {ex.GetBaseException().Message}"
            };
        }
    }

    private static byte[] BuildDnsQuery(ushort txId, string domain, ushort qType)
    {
        using var ms = new MemoryStream(64);
        // Header: ID, Flags (RD=1 -> 0x0100), QDCOUNT=1, ANCOUNT=0, NSCOUNT=0, ARCOUNT=0
        ms.WriteByte((byte)(txId >> 8));
        ms.WriteByte((byte)(txId & 0xFF));
        ms.WriteByte(0x01);
        ms.WriteByte(0x00);
        ms.WriteByte(0x00);
        ms.WriteByte(0x01);
        ms.WriteByte(0x00);
        ms.WriteByte(0x00);
        ms.WriteByte(0x00);
        ms.WriteByte(0x00);
        ms.WriteByte(0x00);
        ms.WriteByte(0x00);

        foreach (var label in domain.Trim('.').Split('.', StringSplitOptions.RemoveEmptyEntries))
        {
            var labelBytes = Encoding.ASCII.GetBytes(label);
            var len = Math.Min(labelBytes.Length, 63);
            ms.WriteByte((byte)len);
            ms.Write(labelBytes, 0, len);
        }

        ms.WriteByte(0x00); // root terminator
        ms.WriteByte((byte)(qType >> 8));
        ms.WriteByte((byte)(qType & 0xFF));
        ms.WriteByte(0x00);
        ms.WriteByte(0x01); // QCLASS = IN
        return ms.ToArray();
    }

    private static string FormatRcode(int rcode) => rcode switch
    {
        1 => "FORMERR",
        2 => "SERVFAIL",
        3 => "NXDOMAIN",
        4 => "NOTIMP",
        5 => "REFUSED",
        _ => rcode.ToString()
    };
}
