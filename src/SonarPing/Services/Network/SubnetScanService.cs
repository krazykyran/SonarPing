using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;

namespace SonarPing.Services.Network;

public enum SubnetScanPhase
{
    Idle,
    Confirming,
    Broadcast,
    Priority,
    Sweep,
    Done,
    Stopped
}

public sealed class ScanCellResult
{
    public bool Success { get; init; }
    public long? RttMs { get; init; }
}

public sealed class HostScanProgress
{
    public required IPAddress Address { get; init; }
    public required ScanColumnKind Column { get; init; }
    public required ScanCellResult Result { get; init; }
}

public sealed class SubnetScanProgress
{
    public SubnetScanPhase Phase { get; init; }
    public int CompletedHosts { get; init; }
    public int TotalHosts { get; init; }
    public string Message { get; init; } = string.Empty;
    public int ResponderCount { get; init; }
    public string ElapsedText { get; init; } = string.Empty;
}

public sealed class SubnetScanService
{
    public const int WarnHostThreshold = 256;
    public const int SecondConfirmHostThreshold = 4096;
    private const int DiscoveryTimeoutMs = 700;

    public async Task RunAsync(
        NetworkAdapterInfo adapter,
        IPAddress targetNetwork,
        int prefixLength,
        bool onLink,
        IProgress<SubnetScanProgress>? progress,
        IProgress<HostScanProgress>? cellProgress,
        CancellationToken cancellationToken)
    {
        var hosts = SubnetMath.ExpandHosts(targetNetwork, prefixLength);
        var total = hosts.Count;
        if (total == 0)
        {
            progress?.Report(new SubnetScanProgress
            {
                Phase = SubnetScanPhase.Done,
                CompletedHosts = 0,
                TotalHosts = 0,
                Message = "No hosts in range.",
                ResponderCount = 0
            });
            return;
        }

        var sw = Stopwatch.StartNew();
        var completed = 0;
        var responders = new ConcurrentDictionary<string, byte>();

        void Report(SubnetScanPhase phase, string message) =>
            progress?.Report(new SubnetScanProgress
            {
                Phase = phase,
                CompletedHosts = Volatile.Read(ref completed),
                TotalHosts = total,
                Message = message,
                ResponderCount = responders.Count,
                ElapsedText = FormatElapsed(sw)
            });

        void NoteSuccess(IPAddress ip)
        {
            responders[ip.ToString()] = 1;
        }

        RawIcmpSession? icmp = null;
        var rawOk = false;
        string? rawError = null;
        if (onLink && prefixLength < 31)
        {
            rawOk = RawIcmpSession.TryOpen(out icmp, out rawError);
        }

        var priority = new List<IPAddress>();
        try
        {
            if (onLink && prefixLength < 31)
            {
                Report(SubnetScanPhase.Broadcast, rawOk
                    ? "Directed-broadcast ICMP discovery…"
                    : $"Broadcast skipped (raw ICMP unavailable: {rawError}). Unicast sweep only.");

                if (rawOk && icmp is not null)
                {
                    var broadcast = SubnetMath.GetBroadcastAddress(targetNetwork, prefixLength);
                    try
                    {
                        var replies = await icmp.CollectBroadcastRepliesAsync(
                            broadcast,
                            TimeSpan.FromMilliseconds(600),
                            cancellationToken).ConfigureAwait(false);

                        foreach (var reply in replies)
                        {
                            if (!SubnetMath.IsInSubnet(reply.Source, targetNetwork, prefixLength))
                            {
                                continue;
                            }

                            priority.Add(reply.Source);
                            NoteSuccess(reply.Source);
                            cellProgress?.Report(new HostScanProgress
                            {
                                Address = reply.Source,
                                Column = ScanColumnKind.Icmp,
                                Result = new ScanCellResult { Success = true, RttMs = reply.RttMs }
                            });
                        }

                        Report(SubnetScanPhase.Broadcast,
                            $"Broadcast found {priority.Count} responder(s) · {FormatElapsed(sw)}");
                    }
                    catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                    {
                        Report(SubnetScanPhase.Stopped, "Stopped during broadcast.");
                        return;
                    }
                    catch (Exception ex)
                    {
                        Report(SubnetScanPhase.Broadcast, $"Broadcast error: {ex.GetBaseException().Message}");
                    }
                }
            }
            else
            {
                Report(SubnetScanPhase.Sweep, onLink
                    ? "Single-host / small prefix — unicast only."
                    : "Off-link — unicast via gateway (broadcast omitted).");
            }

            var prioritySet = new HashSet<string>(priority.Select(p => p.ToString()), StringComparer.Ordinal);
            var remainder = hosts
                .Where(h => !prioritySet.Contains(h.ToString()))
                .OrderBy(SubnetMath.ToUInt32)
                .ToList();

            var hostConcurrency = total > SecondConfirmHostThreshold ? 32 : 64;
            using var gate = new SemaphoreSlim(hostConcurrency, hostConcurrency);

            if (priority.Count > 0)
            {
                Report(SubnetScanPhase.Priority, $"Probing {priority.Count} broadcast responder(s) first…");
                await ScanHostBatchAsync(
                    priority,
                    includeIcmp: false,
                    icmp,
                    gate,
                    () =>
                    {
                        Interlocked.Increment(ref completed);
                        Report(SubnetScanPhase.Priority, "Probing broadcast responders…");
                    },
                    NoteSuccess,
                    cellProgress,
                    cancellationToken).ConfigureAwait(false);
            }

            if (cancellationToken.IsCancellationRequested)
            {
                Report(SubnetScanPhase.Stopped, $"Stopped · {responders.Count} host(s) · {FormatElapsed(sw)}");
                return;
            }

            Report(SubnetScanPhase.Sweep, $"Scanning remaining {remainder.Count} address(es)…");
            await ScanHostBatchAsync(
                remainder,
                includeIcmp: true,
                icmp,
                gate,
                () =>
                {
                    Interlocked.Increment(ref completed);
                    Report(SubnetScanPhase.Sweep, "Scanning remaining addresses…");
                },
                NoteSuccess,
                cellProgress,
                cancellationToken).ConfigureAwait(false);

            var phase = cancellationToken.IsCancellationRequested ? SubnetScanPhase.Stopped : SubnetScanPhase.Done;
            Report(phase, $"{(phase == SubnetScanPhase.Done ? "Done" : "Stopped")} · {responders.Count} host(s) · {FormatElapsed(sw)}");
        }
        finally
        {
            if (icmp is not null)
            {
                await icmp.DisposeAsync().ConfigureAwait(false);
            }
        }
    }

    private static async Task ScanHostBatchAsync(
        IReadOnlyList<IPAddress> hosts,
        bool includeIcmp,
        RawIcmpSession? icmp,
        SemaphoreSlim gate,
        Action onHostFinished,
        Action<IPAddress> noteSuccess,
        IProgress<HostScanProgress>? cellProgress,
        CancellationToken cancellationToken)
    {
        var tasks = hosts.Select(async ip =>
        {
            await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                await ScanOneHostAsync(ip, includeIcmp, icmp, noteSuccess, cellProgress, cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                // swallow
            }
            finally
            {
                onHostFinished();
                gate.Release();
            }
        });

        try
        {
            await Task.WhenAll(tasks).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // expected on stop
        }
    }

    private static async Task ScanOneHostAsync(
        IPAddress ip,
        bool includeIcmp,
        RawIcmpSession? icmp,
        Action<IPAddress> noteSuccess,
        IProgress<HostScanProgress>? cellProgress,
        CancellationToken cancellationToken)
    {
        // Parallel cheap probes with a small cap via Task.WhenAll on the set.
        var jobs = new List<Task>();

        if (includeIcmp)
        {
            jobs.Add(RunColumnAsync(ip, ScanColumnKind.Icmp, async () =>
            {
                if (icmp is not null)
                {
                    var reply = await icmp.PingAsync(ip, TimeSpan.FromMilliseconds(DiscoveryTimeoutMs), cancellationToken)
                        .ConfigureAwait(false);
                    if (reply is not null)
                    {
                        return (true, (long?)reply.Value.RttMs);
                    }
                }

                return await DiscoveryProbes.IcmpPingFallbackAsync(ip, DiscoveryTimeoutMs, cancellationToken)
                    .ConfigureAwait(false);
            }, noteSuccess, cellProgress, cancellationToken));
        }

        jobs.Add(TcpColumn(ip, ScanColumnKind.Ssh, 22, noteSuccess, cellProgress, cancellationToken));
        jobs.Add(TcpColumn(ip, ScanColumnKind.Telnet, 23, noteSuccess, cellProgress, cancellationToken));
        jobs.Add(TcpColumn(ip, ScanColumnKind.Http, 80, noteSuccess, cellProgress, cancellationToken));
        jobs.Add(TcpColumn(ip, ScanColumnKind.Https, 443, noteSuccess, cellProgress, cancellationToken));
        jobs.Add(TcpColumn(ip, ScanColumnKind.Smb, 445, noteSuccess, cellProgress, cancellationToken));
        jobs.Add(TcpColumn(ip, ScanColumnKind.Rdp, 3389, noteSuccess, cellProgress, cancellationToken));

        jobs.Add(RunColumnAsync(ip, ScanColumnKind.Dns,
            () => DiscoveryProbes.DnsQueryAsync(ip, DiscoveryTimeoutMs, cancellationToken),
            noteSuccess, cellProgress, cancellationToken));
        jobs.Add(RunColumnAsync(ip, ScanColumnKind.Ntp,
            () => DiscoveryProbes.NtpAsync(ip, DiscoveryTimeoutMs, cancellationToken),
            noteSuccess, cellProgress, cancellationToken));
        jobs.Add(RunColumnAsync(ip, ScanColumnKind.Snmp,
            () => DiscoveryProbes.SnmpPublicAsync(ip, DiscoveryTimeoutMs, cancellationToken),
            noteSuccess, cellProgress, cancellationToken));

        await Task.WhenAll(jobs).ConfigureAwait(false);
    }

    private static Task TcpColumn(
        IPAddress ip,
        ScanColumnKind column,
        int port,
        Action<IPAddress> noteSuccess,
        IProgress<HostScanProgress>? cellProgress,
        CancellationToken cancellationToken) =>
        RunColumnAsync(
            ip,
            column,
            () => DiscoveryProbes.TcpConnectAsync(ip, port, DiscoveryTimeoutMs, cancellationToken),
            noteSuccess,
            cellProgress,
            cancellationToken);

    private static async Task RunColumnAsync(
        IPAddress ip,
        ScanColumnKind column,
        Func<Task<(bool Ok, long? RttMs)>> probe,
        Action<IPAddress> noteSuccess,
        IProgress<HostScanProgress>? cellProgress,
        CancellationToken cancellationToken)
    {
        if (cancellationToken.IsCancellationRequested)
        {
            return;
        }

        try
        {
            var (ok, rtt) = await probe().ConfigureAwait(false);
            if (!ok)
            {
                return;
            }

            noteSuccess(ip);
            cellProgress?.Report(new HostScanProgress
            {
                Address = ip,
                Column = column,
                Result = new ScanCellResult { Success = true, RttMs = rtt }
            });
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // ignore
        }
        catch
        {
            // discovery is best-effort
        }
    }

    private static string FormatElapsed(Stopwatch sw) =>
        sw.Elapsed.TotalMinutes >= 1
            ? $"{(int)sw.Elapsed.TotalMinutes:D2}:{sw.Elapsed.Seconds:D2}"
            : $"{sw.Elapsed.Seconds:D2}.{sw.Elapsed.Milliseconds / 100:D1}s";

    public static bool IsOnLink(NetworkAdapterInfo adapter, IPAddress networkOrHost, int prefixLength)
    {
        // Target is on-link when the adapter address is inside the scan range's network
        // OR the scan network is inside the adapter prefix (same LAN).
        if (adapter.IsOnLink(networkOrHost))
        {
            return true;
        }

        var scanNet = SubnetMath.GetNetworkAddress(networkOrHost, prefixLength);
        var adapterNet = SubnetMath.GetNetworkAddress(adapter.Address, adapter.PrefixLength);
        if (prefixLength >= adapter.PrefixLength)
        {
            return SubnetMath.IsInSubnet(scanNet, adapter.Address, adapter.PrefixLength);
        }

        // Larger scan than adapter prefix: on-link only if they share adapter network.
        return scanNet.Equals(adapterNet);
    }
}
