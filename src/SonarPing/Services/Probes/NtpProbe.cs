using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using SonarPing.Models;

namespace SonarPing.Services.Probes;

/// <summary>
/// SNTP v4 probe over UDP port 123 (default). Measures round-trip time and inspects stratum.
/// </summary>
public sealed class NtpProbe : IProbe
{
    public ProbeType Type => ProbeType.Ntp;

    public async Task<ProbeResult> ExecuteAsync(HostConfig target, CancellationToken cancellationToken)
    {
        var port = target.EffectivePort > 0 ? target.EffectivePort : 123;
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
                StatusText = resolveError ?? $"Unable to resolve NTP server {target.Address}."
            };
        }

        var ipText = resolvedIp.ToString();
        try
        {
            var packet = new byte[48];
            packet[0] = 0x23; // LI=0, VN=4, Mode=3 (client)

            using var udp = new UdpClient(resolvedIp.AddressFamily);
            udp.Connect(new IPEndPoint(resolvedIp, port));

            var sw = Stopwatch.StartNew();
            await udp.SendAsync(packet, timeoutCts.Token).ConfigureAwait(false);
            var response = await udp.ReceiveAsync(timeoutCts.Token).ConfigureAwait(false);
            sw.Stop();

            var bytes = response.Buffer;
            if (bytes.Length < 48)
            {
                return new ProbeResult
                {
                    TimestampUtc = DateTimeOffset.UtcNow,
                    Success = false,
                    ResolvedIp = ipText,
                    StatusText = "NTP response truncated (< 48 bytes)."
                };
            }

            var mode = bytes[0] & 0x07;
            var stratum = bytes[1];
            var rtt = Math.Max(0, (long)Math.Round(sw.Elapsed.TotalMilliseconds));

            if (mode is not (4 or 5))
            {
                return new ProbeResult
                {
                    TimestampUtc = DateTimeOffset.UtcNow,
                    Success = false,
                    ResolvedIp = ipText,
                    StatusText = $"Unexpected NTP reply mode ({mode})."
                };
            }

            if (stratum == 0)
            {
                return new ProbeResult
                {
                    TimestampUtc = DateTimeOffset.UtcNow,
                    Success = false,
                    ResolvedIp = ipText,
                    StatusText = "NTP server returned Kiss-o'-Death (stratum 0)."
                };
            }

            return new ProbeResult
            {
                TimestampUtc = DateTimeOffset.UtcNow,
                Success = true,
                RttMs = rtt,
                ResolvedIp = ipText,
                StatusText = $"NTP stratum {stratum} ({ipText}): time={rtt}ms"
            };
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return new ProbeResult
            {
                TimestampUtc = DateTimeOffset.UtcNow,
                Success = false,
                ResolvedIp = ipText,
                StatusText = $"NTP query to {ipText}:{port} timed out."
            };
        }
        catch (Exception ex)
        {
            return new ProbeResult
            {
                TimestampUtc = DateTimeOffset.UtcNow,
                Success = false,
                ResolvedIp = ipText,
                StatusText = $"NTP error: {ex.GetBaseException().Message}"
            };
        }
    }
}
