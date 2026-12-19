using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using SonarPing.Models;

namespace SonarPing.Services.Probes;

/// <summary>
/// TCP connect RTT probe. Also used for SSH and Telnet (same engine, distinct <see cref="ProbeType"/>).
/// </summary>
public sealed class TcpProbe : IProbe
{
    public TcpProbe(ProbeType type = ProbeType.Tcp)
    {
        if (!ProbeTypeInfo.UsesTcpConnect(type))
        {
            throw new ArgumentOutOfRangeException(nameof(type), type, "TcpProbe only supports Tcp/Ssh/Telnet.");
        }

        Type = type;
    }

    public ProbeType Type { get; }

    public async Task<ProbeResult> ExecuteAsync(HostConfig target, CancellationToken cancellationToken)
    {
        var defaultPort = ProbeTypeInfo.GetDefaultPort(Type) ?? 443;
        var port = target.EffectivePort > 0 ? target.EffectivePort : defaultPort;
        var label = ProbeTypeInfo.GetDisplayName(Type);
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
                StatusText = resolveError ?? $"Unable to resolve {target.Address}."
            };
        }

        var ipText = resolvedIp.ToString();
        try
        {
            using var socket = new Socket(resolvedIp.AddressFamily, SocketType.Stream, ProtocolType.Tcp)
            {
                NoDelay = true
            };

            var sw = Stopwatch.StartNew();
            await socket.ConnectAsync(new IPEndPoint(resolvedIp, port), timeoutCts.Token)
                .ConfigureAwait(false);
            sw.Stop();

            try
            {
                socket.Shutdown(SocketShutdown.Both);
            }
            catch
            {
                // Ignore graceful shutdown race.
            }

            var rtt = Math.Max(0, (long)Math.Round(sw.Elapsed.TotalMilliseconds));
            return new ProbeResult
            {
                TimestampUtc = DateTimeOffset.UtcNow,
                Success = true,
                RttMs = rtt,
                ResolvedIp = ipText,
                StatusText = $"{label} {ipText}:{port} connected: time={rtt}ms"
            };
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return new ProbeResult
            {
                TimestampUtc = DateTimeOffset.UtcNow,
                Success = false,
                ResolvedIp = ipText,
                StatusText = $"{label} {ipText}:{port} timed out."
            };
        }
        catch (Exception ex)
        {
            return new ProbeResult
            {
                TimestampUtc = DateTimeOffset.UtcNow,
                Success = false,
                ResolvedIp = ipText,
                StatusText = $"{label} {ipText}:{port} failed: {ex.GetBaseException().Message}"
            };
        }
    }
}
