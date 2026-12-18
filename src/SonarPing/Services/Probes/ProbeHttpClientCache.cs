using System.Collections.Concurrent;

namespace SonarPing.Services.Probes;

/// <summary>
/// Shares <see cref="HttpClient"/> instances across probe iterations so embedded
/// targets (e.g. Starlink Dishy) are not flooded with short-lived TCP/HTTP/2 sockets.
/// Mirrors starlink-grpc-tools <c>ChannelContext</c>: keep one channel, drop and
/// recreate it after a transport failure so the next call can recover.
/// </summary>
internal static class ProbeHttpClientCache
{
    private static readonly ConcurrentDictionary<string, Lazy<HttpClient>> Clients = new(StringComparer.Ordinal);

    public static HttpClient GetOrCreate(string key, Func<SocketsHttpHandler> handlerFactory)
    {
        var lazy = Clients.GetOrAdd(
            key,
            static (_, factory) => new Lazy<HttpClient>(
                () =>
                {
                    var handler = factory();
                    // Per-request CancellationToken / HttpClient.Timeout is applied by callers.
                    return new HttpClient(handler, disposeHandler: true)
                    {
                        Timeout = Timeout.InfiniteTimeSpan
                    };
                },
                LazyThreadSafetyMode.ExecutionAndPublication),
            handlerFactory);

        try
        {
            return lazy.Value;
        }
        catch
        {
            // Factory threw (or a prior failed Lazy cached the exception) — drop it so
            // the next caller can rebuild a healthy client.
            Clients.TryRemove(new KeyValuePair<string, Lazy<HttpClient>>(key, lazy));
            throw;
        }
    }

    public static bool IsCached(string key) =>
        Clients.TryGetValue(key, out var lazy) && lazy.IsValueCreated;

    /// <summary>
    /// Close and forget a cached client (starlink-grpc-tools ChannelContext.close on RpcError).
    /// </summary>
    public static void Evict(string key)
    {
        if (!Clients.TryRemove(key, out var lazy))
        {
            return;
        }

        if (!lazy.IsValueCreated)
        {
            return;
        }

        try
        {
            lazy.Value.Dispose();
        }
        catch
        {
            // Ignore dispose races; the entry is already removed.
        }
    }

    public static SocketsHttpHandler CreateHandler(
        TimeSpan connectTimeout,
        bool ignoreTlsErrors,
        bool http2Only)
    {
        var handler = new SocketsHttpHandler
        {
            // One TCP socket per endpoint — critical for Dishy-class embedded devices.
            MaxConnectionsPerServer = 1,
            ConnectTimeout = connectTimeout,
            // Keep the HTTP/2 session warm between probes; close when idle for a while.
            PooledConnectionIdleTimeout = TimeSpan.FromSeconds(60),
            PooledConnectionLifetime = TimeSpan.FromMinutes(10),
            EnableMultipleHttp2Connections = false,
            // gRPC (h2c) must not follow redirects. MaxAutomaticRedirections must stay >= 1 —
            // SocketsHttpHandler throws ArgumentOutOfRangeException on 0 (.NET 10).
            AllowAutoRedirect = !http2Only,
            MaxAutomaticRedirections = 5
        };

        if (ignoreTlsErrors)
        {
            handler.SslOptions.RemoteCertificateValidationCallback = (_, _, _, _) => true;
        }

        return handler;
    }
}
