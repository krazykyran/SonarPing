using System.Net.NetworkInformation;
using SonarPing.Models;

namespace SonarPing.Services.Probes;

public sealed class IcmpProbe : IProbe
{
    public ProbeType Type => ProbeType.Icmp;

    public async Task<ProbeResult> ExecuteAsync(HostConfig target, CancellationToken cancellationToken)
    {
        var host = target.Address.Trim();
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
                StatusText = resolveError ?? $"Unable to resolve {host}."
            };
        }

        var ipText = resolvedIp.ToString();
        try
        {
            using var ping = new Ping();
            var reply = await ping.SendPingAsync(resolvedIp, Math.Max(250, target.TimeoutMs))
                .WaitAsync(timeoutCts.Token)
                .ConfigureAwait(false);

            var replyIp = reply.Address is not null && !reply.Address.Equals(System.Net.IPAddress.Any)
                ? reply.Address.ToString()
                : ipText;

            var success = reply.Status == IPStatus.Success;
            return new ProbeResult
            {
                TimestampUtc = DateTimeOffset.UtcNow,
                Success = success,
                RttMs = success ? reply.RoundtripTime : null,
                ResolvedIp = replyIp,
                StatusText = success
                    ? $"Reply from {replyIp}: time={reply.RoundtripTime}ms"
                    : $"ICMP failed: {reply.Status}"
            };
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return new ProbeResult
            {
                TimestampUtc = DateTimeOffset.UtcNow,
                Success = false,
                ResolvedIp = ipText,
                StatusText = "ICMP timed out."
            };
        }
        catch (Exception ex)
        {
            return new ProbeResult
            {
                TimestampUtc = DateTimeOffset.UtcNow,
                Success = false,
                ResolvedIp = ipText,
                StatusText = $"ICMP error: {ex.GetBaseException().Message}"
            };
        }
    }
}
