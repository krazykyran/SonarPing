using System.Buffers.Binary;
using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using SonarPing.Models;

namespace SonarPing.Services.Probes;

/// <summary>
/// Zero-dependency HTTP/2 gRPC probe supporting:
/// 1) Starlink Dishy default (192.168.100.1:9200, plaintext h2c, /SpaceX.API.Device.Device/Handle get_status)
///    extracting DishGetStatusResponse pop_ping_latency_ms, pop_ping_drop_rate, and throughput.
/// 2) Standard grpc.health.v1.Health/Check RPC for general gRPC servers.
/// </summary>
public sealed class GrpcProbe : IProbe
{
    public const string DefaultStarlinkAddress = "192.168.100.1";
    public const int DefaultStarlinkPort = 9200;
    public const string StarlinkMethodPath = "/SpaceX.API.Device.Device/Handle";
    public const string HealthCheckMethodPath = "/grpc.health.v1.Health/Check";

    public ProbeType Type => ProbeType.Grpc;

    public async Task<ProbeResult> ExecuteAsync(HostConfig target, CancellationToken cancellationToken)
    {
        var isHealthCheck = string.Equals(target.GrpcMode, "HealthCheck", StringComparison.OrdinalIgnoreCase);
        var host = ProbeHelpers.ExtractHostname(
            string.IsNullOrWhiteSpace(target.Address) ? DefaultStarlinkAddress : target.Address);
        var port = target.EffectivePort > 0 ? target.EffectivePort : DefaultStarlinkPort;
        var useTls = target.GrpcUseTls == true;
        var scheme = useTls ? "https" : "http";

        var methodPath = string.IsNullOrWhiteSpace(target.GrpcMethod)
            ? (isHealthCheck ? HealthCheckMethodPath : StarlinkMethodPath)
            : target.GrpcMethod.Trim();
        if (!methodPath.StartsWith('/'))
        {
            methodPath = "/" + methodPath;
        }

        var endpointUri = new Uri($"{scheme}://{host}:{port}{methodPath}");

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(Math.Max(250, target.TimeoutMs));

        var (resolvedIp, resolveError) = await ProbeHelpers.ResolveAddressAsync(host, timeoutCts.Token)
            .ConfigureAwait(false);
        if (resolvedIp is null)
        {
            return new ProbeResult
            {
                TimestampUtc = DateTimeOffset.UtcNow,
                Success = false,
                StatusText = resolveError ?? $"Unable to resolve gRPC host {host}."
            };
        }

        var ipText = resolvedIp.ToString();
        var protobufPayload = isHealthCheck
            ? BuildHealthCheckRequest(target.GrpcServiceName)
            : BuildStarlinkGetStatusRequest();
        var grpcFrame = FrameGrpcMessage(protobufPayload);

        try
        {
            using var handler = new SocketsHttpHandler
            {
                PooledConnectionLifetime = TimeSpan.Zero,
                ConnectTimeout = TimeSpan.FromMilliseconds(Math.Max(250, target.TimeoutMs))
            };

            if (useTls && target.GrpcIgnoreTlsErrors == true)
            {
                handler.SslOptions.RemoteCertificateValidationCallback = (_, _, _, _) => true;
            }

            using var client = new HttpClient(handler)
            {
                Timeout = TimeSpan.FromMilliseconds(Math.Max(250, target.TimeoutMs))
            };

            using var content = new ByteArrayContent(grpcFrame);
            content.Headers.ContentType = new MediaTypeHeaderValue("application/grpc");

            using var request = new HttpRequestMessage(HttpMethod.Post, endpointUri)
            {
                Version = HttpVersion.Version20,
                VersionPolicy = HttpVersionPolicy.RequestVersionExact,
                Content = content
            };
            request.Headers.TE.Add(new TransferCodingWithQualityHeaderValue("trailers"));
            request.Headers.UserAgent.ParseAdd("SonarPing/2.0");

            var sw = Stopwatch.StartNew();
            using var response = await client.SendAsync(
                request,
                HttpCompletionOption.ResponseContentRead,
                timeoutCts.Token).ConfigureAwait(false);
            var responseBytes = await response.Content.ReadAsByteArrayAsync(timeoutCts.Token)
                .ConfigureAwait(false);
            sw.Stop();

            var rpcRttMs = Math.Max(0, (long)Math.Round(sw.Elapsed.TotalMilliseconds));

            if (!response.IsSuccessStatusCode)
            {
                return new ProbeResult
                {
                    TimestampUtc = DateTimeOffset.UtcNow,
                    Success = false,
                    ResolvedIp = ipText,
                    StatusText = $"gRPC HTTP {(int)response.StatusCode} {response.ReasonPhrase}"
                };
            }

            var grpcStatus = ReadGrpcStatus(response);
            var grpcMessage = ReadHeaderOrTrailer(response, "grpc-message");
            if (grpcStatus != 0)
            {
                var detail = string.IsNullOrWhiteSpace(grpcMessage)
                    ? string.Empty
                    : $" ({Uri.UnescapeDataString(grpcMessage)})";
                return new ProbeResult
                {
                    TimestampUtc = DateTimeOffset.UtcNow,
                    Success = false,
                    ResolvedIp = ipText,
                    StatusText = $"gRPC status {grpcStatus}{detail}"
                };
            }

            var msgBytes = UnframeGrpcMessage(responseBytes);

            if (isHealthCheck)
            {
                var servingStatus = ParseHealthServingStatus(msgBytes);
                var ok = servingStatus == 1; // SERVING
                return new ProbeResult
                {
                    TimestampUtc = DateTimeOffset.UtcNow,
                    Success = ok,
                    RttMs = ok ? rpcRttMs : null,
                    ResolvedIp = ipText,
                    StatusText = ok
                        ? $"gRPC Health SERVING ({ipText}:{port}): time={rpcRttMs}ms"
                        : $"gRPC Health {FormatServingStatus(servingStatus)} ({ipText}:{port})"
                };
            }

            // Starlink Dishy get_status response
            if (TryParseStarlinkDishStatus(msgBytes, out var dish))
            {
                var dropPct = dish.HasDropRate ? Math.Clamp(dish.PopPingDropRate * 100f, 0f, 100f) : 0f;
                var downMbps = dish.DownlinkBps / 1_000_000f;
                var upMbps = dish.UplinkBps / 1_000_000f;

                if (dish.HasDropRate && dish.PopPingDropRate >= 0.999f)
                {
                    return new ProbeResult
                    {
                        TimestampUtc = DateTimeOffset.UtcNow,
                        Success = false,
                        ResolvedIp = ipText,
                        StatusText = $"Starlink Dishy PoP 100% packet drop (state={FormatDishState(dish.State)}, RPC {rpcRttMs}ms)"
                    };
                }

                var measuredMs = dish.HasLatency && dish.PopPingLatencyMs > 0f
                    ? (long)Math.Round(dish.PopPingLatencyMs)
                    : rpcRttMs;

                var throughputPart = (dish.DownlinkBps > 0f || dish.UplinkBps > 0f)
                    ? $" · ↓{downMbps:0.0} / ↑{upMbps:0.0} Mbps"
                    : string.Empty;
                var dropPart = dish.HasDropRate ? $" · {dropPct:0.#}% drop" : string.Empty;

                return new ProbeResult
                {
                    TimestampUtc = DateTimeOffset.UtcNow,
                    Success = true,
                    RttMs = measuredMs,
                    ResolvedIp = ipText,
                    StatusText = $"Starlink PoP {measuredMs}ms (RPC {rpcRttMs}ms){throughputPart}{dropPart}"
                };
            }

            // Fallback: valid gRPC OK reply from a non-Starlink endpoint
            return new ProbeResult
            {
                TimestampUtc = DateTimeOffset.UtcNow,
                Success = true,
                RttMs = rpcRttMs,
                ResolvedIp = ipText,
                StatusText = $"gRPC OK {ipText}:{port}{methodPath}: time={rpcRttMs}ms"
            };
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return new ProbeResult
            {
                TimestampUtc = DateTimeOffset.UtcNow,
                Success = false,
                ResolvedIp = ipText,
                StatusText = $"gRPC {ipText}:{port} timed out."
            };
        }
        catch (Exception ex)
        {
            return new ProbeResult
            {
                TimestampUtc = DateTimeOffset.UtcNow,
                Success = false,
                ResolvedIp = ipText,
                StatusText = $"gRPC error: {ex.GetBaseException().Message}"
            };
        }
    }

    /// <summary>
    /// SpaceX.API.Device.Request { get_status (field 1004, wire type 2) = empty GetStatusRequest }.
    /// Tag = (1004 &lt;&lt; 3) | 2 = 8034 -> varint [0xE2, 0x3E], length [0x00].
    /// </summary>
    private static byte[] BuildStarlinkGetStatusRequest() => [0xE2, 0x3E, 0x00];

    /// <summary>grpc.health.v1.HealthCheckRequest { string service = 1; }</summary>
    private static byte[] BuildHealthCheckRequest(string? serviceName)
    {
        if (string.IsNullOrWhiteSpace(serviceName))
        {
            return Array.Empty<byte>();
        }

        var strBytes = Encoding.UTF8.GetBytes(serviceName.Trim());
        using var ms = new MemoryStream(strBytes.Length + 6);
        ms.WriteByte(0x0A); // field 1, wire type 2
        WriteVarint(ms, (ulong)strBytes.Length);
        ms.Write(strBytes, 0, strBytes.Length);
        return ms.ToArray();
    }

    private static byte[] FrameGrpcMessage(byte[] payload)
    {
        var frame = new byte[5 + payload.Length];
        frame[0] = 0; // compression flag = uncompressed
        BinaryPrimitives.WriteUInt32BigEndian(frame.AsSpan(1, 4), (uint)payload.Length);
        Buffer.BlockCopy(payload, 0, frame, 5, payload.Length);
        return frame;
    }

    private static ReadOnlySpan<byte> UnframeGrpcMessage(byte[] framed)
    {
        if (framed.Length < 5)
        {
            return ReadOnlySpan<byte>.Empty;
        }

        var len = (int)BinaryPrimitives.ReadUInt32BigEndian(framed.AsSpan(1, 4));
        if (len <= 0 || 5 + len > framed.Length)
        {
            return ReadOnlySpan<byte>.Empty;
        }

        return framed.AsSpan(5, len);
    }

    private static int ReadGrpcStatus(HttpResponseMessage response)
    {
        var raw = ReadHeaderOrTrailer(response, "grpc-status");
        return int.TryParse(raw, out var code) ? code : 0;
    }

    private static string? ReadHeaderOrTrailer(HttpResponseMessage response, string name)
    {
        if (response.TrailingHeaders.TryGetValues(name, out var trailerVals))
        {
            return trailerVals.FirstOrDefault();
        }

        if (response.Headers.TryGetValues(name, out var headerVals))
        {
            return headerVals.FirstOrDefault();
        }

        return null;
    }

    private static int ParseHealthServingStatus(ReadOnlySpan<byte> msg)
    {
        var offset = 0;
        while (offset < msg.Length)
        {
            if (!TryReadVarint(msg, ref offset, out var tag)) break;
            var fieldNumber = (int)(tag >> 3);
            var wireType = (int)(tag & 0x07);
            if (fieldNumber == 1 && wireType == 0 && TryReadVarint(msg, ref offset, out var val))
            {
                return (int)val;
            }

            if (!SkipWireField(msg, ref offset, wireType)) break;
        }

        return 0;
    }

    private static bool TryParseStarlinkDishStatus(ReadOnlySpan<byte> outerResponse, out StarlinkDishStatus status)
    {
        status = default;
        var offset = 0;
        while (offset < outerResponse.Length)
        {
            if (!TryReadVarint(outerResponse, ref offset, out var tag)) break;
            var fieldNumber = (int)(tag >> 3);
            var wireType = (int)(tag & 0x07);

            // Response.dish_get_status = field 2004 (length-delimited)
            if (fieldNumber == 2004 && wireType == 2)
            {
                if (!TryReadVarint(outerResponse, ref offset, out var lenU) || offset + (int)lenU > outerResponse.Length)
                {
                    return false;
                }

                var inner = outerResponse.Slice(offset, (int)lenU);
                ParseDishGetStatusInner(inner, ref status);
                return true;
            }

            if (!SkipWireField(outerResponse, ref offset, wireType)) break;
        }

        return false;
    }

    private static void ParseDishGetStatusInner(ReadOnlySpan<byte> inner, ref StarlinkDishStatus status)
    {
        var offset = 0;
        while (offset < inner.Length)
        {
            if (!TryReadVarint(inner, ref offset, out var tag)) break;
            var fieldNumber = (int)(tag >> 3);
            var wireType = (int)(tag & 0x07);

            if (wireType == 5 && offset + 4 <= inner.Length) // 32-bit float
            {
                var f = BitConverter.Int32BitsToSingle(BinaryPrimitives.ReadInt32LittleEndian(inner.Slice(offset, 4)));
                offset += 4;
                switch (fieldNumber)
                {
                    case 1003: // pop_ping_drop_rate
                        status.PopPingDropRate = f;
                        status.HasDropRate = true;
                        break;
                    case 1007: // downlink_throughput_bps
                        status.DownlinkBps = f;
                        break;
                    case 1008: // uplink_throughput_bps
                        status.UplinkBps = f;
                        break;
                    case 1009: // pop_ping_latency_ms
                        status.PopPingLatencyMs = f;
                        status.HasLatency = true;
                        break;
                }
            }
            else if (fieldNumber == 1006 && wireType == 0 && TryReadVarint(inner, ref offset, out var stateVal))
            {
                status.State = (int)stateVal;
            }
            else if (!SkipWireField(inner, ref offset, wireType))
            {
                break;
            }
        }
    }

    private static void WriteVarint(MemoryStream ms, ulong value)
    {
        while (value >= 0x80)
        {
            ms.WriteByte((byte)((value & 0x7F) | 0x80));
            value >>= 7;
        }

        ms.WriteByte((byte)value);
    }

    private static bool TryReadVarint(ReadOnlySpan<byte> data, ref int offset, out ulong value)
    {
        value = 0;
        var shift = 0;
        while (offset < data.Length && shift < 64)
        {
            var b = data[offset++];
            value |= (ulong)(b & 0x7F) << shift;
            if ((b & 0x80) == 0)
            {
                return true;
            }

            shift += 7;
        }

        return false;
    }

    private static bool SkipWireField(ReadOnlySpan<byte> data, ref int offset, int wireType)
    {
        switch (wireType)
        {
            case 0: // varint
                return TryReadVarint(data, ref offset, out _);
            case 1: // 64-bit
                if (offset + 8 > data.Length) return false;
                offset += 8;
                return true;
            case 2: // length-delimited
                if (!TryReadVarint(data, ref offset, out var len)) return false;
                if (len > (ulong)(data.Length - offset)) return false;
                offset += (int)len;
                return true;
            case 5: // 32-bit
                if (offset + 4 > data.Length) return false;
                offset += 4;
                return true;
            default:
                return false;
        }
    }

    private static string FormatServingStatus(int status) => status switch
    {
        1 => "SERVING",
        2 => "NOT_SERVING",
        3 => "SERVICE_UNKNOWN",
        _ => "UNKNOWN"
    };

    private static string FormatDishState(int state) => state switch
    {
        1 => "CONNECTED",
        2 => "BOOTING",
        3 => "SEARCHING",
        4 => "STOWED",
        5 => "THERMAL_SHUTDOWN",
        6 => "SLEEPING",
        7 => "MOVING",
        _ => $"STATE_{state}"
    };

    private struct StarlinkDishStatus
    {
        public float PopPingLatencyMs;
        public bool HasLatency;
        public float PopPingDropRate;
        public bool HasDropRate;
        public float DownlinkBps;
        public float UplinkBps;
        public int State;
    }
}
