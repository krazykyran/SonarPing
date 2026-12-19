using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;

namespace SonarPing.Services.Network;

/// <summary>
/// Shared raw ICMP socket for directed-broadcast multi-reply collection and demuxed unicast echoes.
/// Requires Administrator (or equivalent) on Windows; <see cref="TryOpen"/> returns false otherwise.
/// </summary>
public sealed class RawIcmpSession : IAsyncDisposable
{
    private readonly Socket _socket;
    private readonly ushort _identifier;
    private readonly ConcurrentDictionary<ushort, PendingEcho> _pending = new();
    private readonly ConcurrentBag<IcmpReply> _broadcastReplies = new();
    private readonly CancellationTokenSource _listenCts = new();
    private readonly Task _listenTask;
    private int _nextSequence = 1;
    private int _broadcastMode;

    private RawIcmpSession(Socket socket, ushort identifier)
    {
        _socket = socket;
        _identifier = identifier;
        _listenTask = Task.Run(() => ListenLoopAsync(_listenCts.Token));
    }

    public bool IsOpen => _socket.Connected || _socket.IsBound || _socket.Handle != nint.Zero;

    public static bool TryOpen(out RawIcmpSession? session, out string? error)
    {
        session = null;
        error = null;
        try
        {
            var socket = new Socket(AddressFamily.InterNetwork, SocketType.Raw, ProtocolType.Icmp);
            socket.Bind(new IPEndPoint(IPAddress.Any, 0));
            socket.ReceiveBufferSize = 256 * 1024;
            var id = (ushort)(Environment.ProcessId & 0xFFFF);
            if (id == 0)
            {
                id = 1;
            }

            session = new RawIcmpSession(socket, id);
            return true;
        }
        catch (Exception ex)
        {
            error = ex.GetBaseException().Message;
            return false;
        }
    }

    public async Task<IReadOnlyList<IcmpReply>> CollectBroadcastRepliesAsync(
        IPAddress directedBroadcast,
        TimeSpan listenWindow,
        CancellationToken cancellationToken)
    {
        Interlocked.Exchange(ref _broadcastMode, 1);
        while (_broadcastReplies.TryTake(out _))
        {
            // drain
        }

        var sw = Stopwatch.StartNew();
        var payload = BuildEchoRequest(sequence: 1, payloadLength: 32);
        try
        {
            await _socket.SendToAsync(payload, SocketFlags.None, new IPEndPoint(directedBroadcast, 0), cancellationToken)
                .ConfigureAwait(false);
        }
        catch (Exception)
        {
            Interlocked.Exchange(ref _broadcastMode, 0);
            throw;
        }

        try
        {
            await Task.Delay(listenWindow, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            // listen window ended via linked timeout — treat as normal
        }
        finally
        {
            Interlocked.Exchange(ref _broadcastMode, 0);
        }

        var approxRtt = Math.Max(0, (long)Math.Round(sw.Elapsed.TotalMilliseconds));
        var list = new List<IcmpReply>();
        while (_broadcastReplies.TryTake(out var reply))
        {
            // Broadcast bag stores RttMs=0; stamp approximate listen latency for display.
            list.Add(reply with { RttMs = approxRtt });
        }

        return list
            .GroupBy(r => r.Source.ToString())
            .Select(g => g.MinBy(r => r.RttMs)!)
            .OrderBy(r => SubnetMath.ToUInt32(r.Source))
            .ToList();
    }

    public async Task<IcmpReply?> PingAsync(IPAddress target, TimeSpan timeout, CancellationToken cancellationToken)
    {
        var seq = (ushort)(Interlocked.Increment(ref _nextSequence) & 0xFFFF);
        if (seq == 0)
        {
            seq = (ushort)(Interlocked.Increment(ref _nextSequence) & 0xFFFF);
        }

        var tcs = new TaskCompletionSource<IcmpReply>(TaskCreationOptions.RunContinuationsAsynchronously);
        var pending = new PendingEcho(tcs, Stopwatch.StartNew());
        if (!_pending.TryAdd(seq, pending))
        {
            return null;
        }

        try
        {
            var packet = BuildEchoRequest(seq, payloadLength: 32);
            await _socket.SendToAsync(packet, SocketFlags.None, new IPEndPoint(target, 0), cancellationToken)
                .ConfigureAwait(false);

            using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            linked.CancelAfter(timeout);
            return await tcs.Task.WaitAsync(linked.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return null;
        }
        finally
        {
            _pending.TryRemove(seq, out _);
        }
    }

    private async Task ListenLoopAsync(CancellationToken cancellationToken)
    {
        var buffer = new byte[1500];
        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                var result = await _socket.ReceiveFromAsync(
                    buffer.AsMemory(),
                    SocketFlags.None,
                    new IPEndPoint(IPAddress.Any, 0),
                    cancellationToken).ConfigureAwait(false);

                if (!TryParseEchoReply(buffer.AsSpan(0, result.ReceivedBytes), out var id, out var seq, out _))
                {
                    continue;
                }

                if (id != _identifier)
                {
                    continue;
                }

                var source = result.RemoteEndPoint is IPEndPoint ep ? ep.Address : IPAddress.None;
                if (source.Equals(IPAddress.None))
                {
                    continue;
                }

                if (Volatile.Read(ref _broadcastMode) != 0)
                {
                    _broadcastReplies.Add(new IcmpReply(source, RttMs: 0));
                }

                if (_pending.TryRemove(seq, out var pending))
                {
                    var rtt = Math.Max(0, (long)Math.Round(pending.Stopwatch.Elapsed.TotalMilliseconds));
                    pending.Completion.TrySetResult(new IcmpReply(source, rtt));
                }
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch
            {
                if (cancellationToken.IsCancellationRequested)
                {
                    break;
                }

                await Task.Delay(5, CancellationToken.None).ConfigureAwait(false);
            }
        }
    }

    private byte[] BuildEchoRequest(ushort sequence, int payloadLength)
    {
        // ICMP Echo Request: type=8 code=0 checksum id seq + payload
        var packet = new byte[8 + payloadLength];
        packet[0] = 8;
        packet[1] = 0;
        packet[4] = (byte)(_identifier >> 8);
        packet[5] = (byte)_identifier;
        packet[6] = (byte)(sequence >> 8);
        packet[7] = (byte)sequence;
        for (var i = 0; i < payloadLength; i++)
        {
            packet[8 + i] = (byte)i;
        }

        var sum = Checksum(packet);
        packet[2] = (byte)(sum >> 8);
        packet[3] = (byte)sum;
        return packet;
    }

    private static bool TryParseEchoReply(ReadOnlySpan<byte> buffer, out ushort id, out ushort seq, out long ignored)
    {
        id = 0;
        seq = 0;
        ignored = 0;

        // May include IPv4 header (20+ bytes) when received on raw socket.
        var offset = 0;
        if (buffer.Length >= 20 && (buffer[0] >> 4) == 4)
        {
            var ihl = (buffer[0] & 0x0F) * 4;
            if (ihl < 20 || buffer.Length < ihl + 8)
            {
                return false;
            }

            offset = ihl;
        }

        if (buffer.Length < offset + 8)
        {
            return false;
        }

        var type = buffer[offset];
        if (type != 0) // Echo Reply
        {
            return false;
        }

        id = (ushort)((buffer[offset + 4] << 8) | buffer[offset + 5]);
        seq = (ushort)((buffer[offset + 6] << 8) | buffer[offset + 7]);
        return true;
    }

    private static ushort Checksum(ReadOnlySpan<byte> data)
    {
        uint sum = 0;
        for (var i = 0; i + 1 < data.Length; i += 2)
        {
            sum += (ushort)((data[i] << 8) | data[i + 1]);
        }

        if ((data.Length & 1) != 0)
        {
            sum += (ushort)(data[^1] << 8);
        }

        while (sum >> 16 != 0)
        {
            sum = (sum & 0xFFFF) + (sum >> 16);
        }

        return (ushort)~sum;
    }

    public async ValueTask DisposeAsync()
    {
        _listenCts.Cancel();
        try
        {
            await _listenTask.ConfigureAwait(false);
        }
        catch
        {
            // ignore
        }

        foreach (var p in _pending.Values)
        {
            p.Completion.TrySetCanceled();
        }

        _pending.Clear();
        _socket.Dispose();
        _listenCts.Dispose();
    }

    private sealed record PendingEcho(TaskCompletionSource<IcmpReply> Completion, Stopwatch Stopwatch);
}

public readonly record struct IcmpReply(IPAddress Source, long RttMs);
