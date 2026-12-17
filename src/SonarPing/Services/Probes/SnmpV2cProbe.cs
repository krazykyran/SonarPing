using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using SonarPing.Models;

namespace SonarPing.Services.Probes;

/// <summary>
/// Zero-dependency SNMPv2c GET probe over UDP port 161 (default).
/// Encodes an ASN.1 BER SNMPv2c GetRequest for the configured OID (default sysUpTime.0)
/// and validates the GetResponse packet + request ID + error-status.
/// </summary>
public sealed class SnmpV2cProbe : IProbe
{
    public const string DefaultOid = "1.3.6.1.2.1.1.3.0";

    public ProbeType Type => ProbeType.SnmpV2c;

    public async Task<ProbeResult> ExecuteAsync(HostConfig target, CancellationToken cancellationToken)
    {
        var port = target.EffectivePort > 0 ? target.EffectivePort : 161;
        var community = string.IsNullOrWhiteSpace(target.SnmpCommunity) ? "public" : target.SnmpCommunity.Trim();
        var oid = string.IsNullOrWhiteSpace(target.SnmpOid) ? DefaultOid : target.SnmpOid.Trim();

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
                StatusText = resolveError ?? $"Unable to resolve SNMP host {target.Address}."
            };
        }

        var ipText = resolvedIp.ToString();
        byte[] packet;
        int requestId;
        try
        {
            requestId = Random.Shared.Next(1, int.MaxValue);
            packet = BuildSnmpV2cGetRequest(community, requestId, oid);
        }
        catch (Exception ex)
        {
            return new ProbeResult
            {
                TimestampUtc = DateTimeOffset.UtcNow,
                Success = false,
                ResolvedIp = ipText,
                StatusText = $"Invalid SNMP OID '{oid}': {ex.Message}"
            };
        }

        try
        {
            using var udp = new UdpClient(resolvedIp.AddressFamily);
            udp.Connect(new IPEndPoint(resolvedIp, port));

            var sw = Stopwatch.StartNew();
            await udp.SendAsync(packet, timeoutCts.Token).ConfigureAwait(false);
            var response = await udp.ReceiveAsync(timeoutCts.Token).ConfigureAwait(false);
            sw.Stop();

            var rtt = Math.Max(0, (long)Math.Round(sw.Elapsed.TotalMilliseconds));
            if (!TryParseGetResponse(response.Buffer, out var respId, out var errorStatus, out var valueSummary, out var parseError))
            {
                return new ProbeResult
                {
                    TimestampUtc = DateTimeOffset.UtcNow,
                    Success = false,
                    ResolvedIp = ipText,
                    StatusText = $"SNMPv2c malformed response: {parseError}"
                };
            }

            if (respId != requestId)
            {
                return new ProbeResult
                {
                    TimestampUtc = DateTimeOffset.UtcNow,
                    Success = false,
                    ResolvedIp = ipText,
                    StatusText = "SNMPv2c response request-id mismatch."
                };
            }

            if (errorStatus != 0)
            {
                return new ProbeResult
                {
                    TimestampUtc = DateTimeOffset.UtcNow,
                    Success = false,
                    ResolvedIp = ipText,
                    StatusText = $"SNMPv2c agent error-status={errorStatus}"
                };
            }

            var detail = string.IsNullOrEmpty(valueSummary) ? string.Empty : $" [{valueSummary}]";
            return new ProbeResult
            {
                TimestampUtc = DateTimeOffset.UtcNow,
                Success = true,
                RttMs = rtt,
                ResolvedIp = ipText,
                StatusText = $"SNMPv2c {ipText}:{port}{detail}: time={rtt}ms"
            };
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return new ProbeResult
            {
                TimestampUtc = DateTimeOffset.UtcNow,
                Success = false,
                ResolvedIp = ipText,
                StatusText = $"SNMPv2c {ipText}:{port} timed out (check community/firewall)."
            };
        }
        catch (Exception ex)
        {
            return new ProbeResult
            {
                TimestampUtc = DateTimeOffset.UtcNow,
                Success = false,
                ResolvedIp = ipText,
                StatusText = $"SNMPv2c error: {ex.GetBaseException().Message}"
            };
        }
    }

    private static byte[] BuildSnmpV2cGetRequest(string community, int requestId, string oidText)
    {
        var oidBytes = EncodeOid(oidText);
        var nullBytes = new byte[] { 0x05, 0x00 };

        // VarBind = SEQUENCE { OID, NULL }
        var varBind = WrapTlv(0x30, Concat(oidBytes, nullBytes));
        // VarBindList = SEQUENCE { VarBind }
        var varBindList = WrapTlv(0x30, varBind);

        // GetRequest-PDU = [0] IMPLICIT SEQUENCE { request-id, error-status=0, error-index=0, varBindList }
        var pduBody = Concat(
            EncodeInteger(requestId),
            EncodeInteger(0),
            EncodeInteger(0),
            varBindList);
        var pdu = WrapTlv(0xA0, pduBody);

        // Message = SEQUENCE { version=1 (v2c), community, pdu }
        var msgBody = Concat(
            EncodeInteger(1),
            WrapTlv(0x04, Encoding.UTF8.GetBytes(community)),
            pdu);
        return WrapTlv(0x30, msgBody);
    }

    private static byte[] EncodeOid(string oidText)
    {
        var parts = oidText.Trim('.').Split('.', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 2)
        {
            throw new FormatException("OID must have at least two arcs.");
        }

        var arcs = new uint[parts.Length];
        for (var i = 0; i < parts.Length; i++)
        {
            arcs[i] = uint.Parse(parts[i]);
        }

        using var ms = new MemoryStream(32);
        ms.WriteByte((byte)(arcs[0] * 40 + arcs[1]));
        for (var i = 2; i < arcs.Length; i++)
        {
            WriteBase128(ms, arcs[i]);
        }

        return WrapTlv(0x06, ms.ToArray());
    }

    private static void WriteBase128(MemoryStream ms, uint value)
    {
        Span<byte> buf = stackalloc byte[5];
        var count = 0;
        buf[count++] = (byte)(value & 0x7F);
        value >>= 7;
        while (value > 0)
        {
            buf[count++] = (byte)((value & 0x7F) | 0x80);
            value >>= 7;
        }

        for (var i = count - 1; i >= 0; i--)
        {
            ms.WriteByte(buf[i]);
        }
    }

    private static byte[] EncodeInteger(int value)
    {
        Span<byte> buf = stackalloc byte[5];
        var idx = 4;
        var v = value;
        do
        {
            buf[idx--] = (byte)(v & 0xFF);
            v >>= 8;
        } while (v != 0 && idx >= 0);

        // Ensure positive BER integer has a leading 0x00 if MSB is set.
        if (value >= 0 && (buf[idx + 1] & 0x80) != 0)
        {
            buf[idx--] = 0x00;
        }

        var payload = buf[(idx + 1)..].ToArray();
        return WrapTlv(0x02, payload);
    }

    private static byte[] WrapTlv(byte tag, byte[] payload)
    {
        using var ms = new MemoryStream(payload.Length + 6);
        ms.WriteByte(tag);
        if (payload.Length < 128)
        {
            ms.WriteByte((byte)payload.Length);
        }
        else if (payload.Length < 256)
        {
            ms.WriteByte(0x81);
            ms.WriteByte((byte)payload.Length);
        }
        else
        {
            ms.WriteByte(0x82);
            ms.WriteByte((byte)(payload.Length >> 8));
            ms.WriteByte((byte)(payload.Length & 0xFF));
        }

        ms.Write(payload, 0, payload.Length);
        return ms.ToArray();
    }

    private static byte[] Concat(params byte[][] arrays)
    {
        var total = arrays.Sum(a => a.Length);
        var result = new byte[total];
        var offset = 0;
        foreach (var arr in arrays)
        {
            Buffer.BlockCopy(arr, 0, result, offset, arr.Length);
            offset += arr.Length;
        }

        return result;
    }

    private static bool TryParseGetResponse(
        byte[] buffer,
        out int requestId,
        out int errorStatus,
        out string valueSummary,
        out string error)
    {
        requestId = 0;
        errorStatus = 0;
        valueSummary = string.Empty;
        error = string.Empty;

        var offset = 0;
        if (!ReadTlv(buffer, ref offset, out var msgTag, out var msgPayload) || msgTag != 0x30)
        {
            error = "Missing outer SEQUENCE.";
            return false;
        }

        var p = 0;
        // version
        if (!ReadTlv(msgPayload, ref p, out var verTag, out _) || verTag != 0x02)
        {
            error = "Missing version INTEGER.";
            return false;
        }

        // community
        if (!ReadTlv(msgPayload, ref p, out var commTag, out _) || commTag != 0x04)
        {
            error = "Missing community OCTET STRING.";
            return false;
        }

        // GetResponse-PDU (0xA2)
        if (!ReadTlv(msgPayload, ref p, out var pduTag, out var pduPayload) || pduTag != 0xA2)
        {
            error = $"Expected GetResponse PDU (0xA2), got 0x{pduTag:X2}.";
            return false;
        }

        var q = 0;
        if (!ReadTlv(pduPayload, ref q, out var reqTag, out var reqBytes) || reqTag != 0x02)
        {
            error = "Missing request-id.";
            return false;
        }

        requestId = DecodeInt(reqBytes);

        if (!ReadTlv(pduPayload, ref q, out var errTag, out var errBytes) || errTag != 0x02)
        {
            error = "Missing error-status.";
            return false;
        }

        errorStatus = DecodeInt(errBytes);

        // Skip error-index
        if (!ReadTlv(pduPayload, ref q, out _, out _))
        {
            return true;
        }

        // Optional VarBindList summary
        if (ReadTlv(pduPayload, ref q, out var vblTag, out var vblPayload) && vblTag == 0x30)
        {
            var r = 0;
            if (ReadTlv(vblPayload, ref r, out var vbTag, out var vbPayload) && vbTag == 0x30)
            {
                var s = 0;
                // Skip OID
                if (ReadTlv(vbPayload, ref s, out _, out _)
                    && ReadTlv(vbPayload, ref s, out var valTag, out var valPayload))
                {
                    valueSummary = FormatValue(valTag, valPayload);
                }
            }
        }

        return true;
    }

    private static string FormatValue(byte tag, byte[] payload)
    {
        switch (tag)
        {
            case 0x43: // TimeTicks (hundredths of a second)
                var ticks = DecodeUInt(payload);
                var ts = TimeSpan.FromMilliseconds(ticks * 10.0);
                return ts.Days > 0
                    ? $"up {ts.Days}d {ts.Hours}h {ts.Minutes}m"
                    : $"up {ts.Hours}h {ts.Minutes}m {ts.Seconds}s";
            case 0x02: // INTEGER
                return DecodeInt(payload).ToString();
            case 0x41: // Counter32
            case 0x42: // Gauge32
                return DecodeUInt(payload).ToString();
            case 0x04: // OCTET STRING
                var str = Encoding.UTF8.GetString(payload).Trim();
                return str.Length > 32 ? str[..32] + "…" : str;
            case 0x80:
                return "noSuchObject";
            case 0x81:
                return "noSuchInstance";
            case 0x82:
                return "endOfMibView";
            default:
                return string.Empty;
        }
    }

    private static bool ReadTlv(byte[] data, ref int offset, out byte tag, out byte[] payload)
    {
        tag = 0;
        payload = Array.Empty<byte>();
        if (offset + 2 > data.Length)
        {
            return false;
        }

        tag = data[offset++];
        int len = data[offset++];
        if ((len & 0x80) != 0)
        {
            var numBytes = len & 0x7F;
            if (numBytes == 0 || numBytes > 4 || offset + numBytes > data.Length)
            {
                return false;
            }

            len = 0;
            for (var i = 0; i < numBytes; i++)
            {
                len = (len << 8) | data[offset++];
            }
        }

        if (len < 0 || offset + len > data.Length)
        {
            return false;
        }

        payload = new byte[len];
        Buffer.BlockCopy(data, offset, payload, 0, len);
        offset += len;
        return true;
    }

    private static int DecodeInt(byte[] bytes)
    {
        if (bytes.Length == 0)
        {
            return 0;
        }

        var result = (bytes[0] & 0x80) != 0 ? -1 : 0;
        foreach (var b in bytes)
        {
            result = (result << 8) | b;
        }

        return result;
    }

    private static ulong DecodeUInt(byte[] bytes)
    {
        ulong result = 0;
        foreach (var b in bytes)
        {
            result = (result << 8) | b;
        }

        return result;
    }
}
