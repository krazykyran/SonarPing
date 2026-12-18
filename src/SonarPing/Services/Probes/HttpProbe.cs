using System.Diagnostics;
using System.Net.Http.Headers;
using SonarPing.Models;

namespace SonarPing.Services.Probes;

/// <summary>
/// HTTP/HTTPS probe measuring Time-To-First-Byte (response headers) RTT and validating status codes.
/// </summary>
public sealed class HttpProbe : IProbe
{
    public ProbeType Type => ProbeType.Http;

    public async Task<ProbeResult> ExecuteAsync(HostConfig target, CancellationToken cancellationToken)
    {
        var rawUrl = target.Address.Trim();
        if (!rawUrl.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
            && !rawUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            rawUrl = "https://" + rawUrl;
        }

        if (!Uri.TryCreate(rawUrl, UriKind.Absolute, out var uri))
        {
            return new ProbeResult
            {
                TimestampUtc = DateTimeOffset.UtcNow,
                Success = false,
                StatusText = $"Invalid HTTP URL: {target.Address}"
            };
        }

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(Math.Max(250, target.TimeoutMs));

        var (resolvedIp, _) = await ProbeHelpers.ResolveAddressAsync(uri.Host, timeoutCts.Token)
            .ConfigureAwait(false);
        var ipText = resolvedIp?.ToString();

        var method = string.Equals(target.HttpMethod, "GET", StringComparison.OrdinalIgnoreCase)
            ? HttpMethod.Get
            : HttpMethod.Head;
        var minStatus = target.HttpExpectedStatusMin ?? 200;
        var maxStatus = target.HttpExpectedStatusMax ?? 399;

        try
        {
            // Share one handler per host so we do not churn sockets against light embedded GEMs
            // (Dishy web UI on :80 is the same class of device as the gRPC API on :9200).
            var ignoreTls = target.HttpIgnoreTlsErrors == true;
            var connectTimeout = TimeSpan.FromMilliseconds(Math.Max(250, target.TimeoutMs));
            var clientKey = $"http|{uri.Scheme}|{uri.Host}|{uri.Port}|tlsIgnore={ignoreTls}";
            var client = ProbeHttpClientCache.GetOrCreate(
                clientKey,
                () => ProbeHttpClientCache.CreateHandler(connectTimeout, ignoreTls, http2Only: false));

            using var request = new HttpRequestMessage(method, uri);
            request.Headers.CacheControl = new CacheControlHeaderValue { NoCache = true, NoStore = true };
            // HTTP/1.1: ask the server to close after the response so keep-alive slots are not held.
            request.Headers.ConnectionClose = true;
            request.Headers.UserAgent.ParseAdd("SonarPing/2.0");

            var sw = Stopwatch.StartNew();
            using var response = await client.SendAsync(
                request,
                HttpCompletionOption.ResponseHeadersRead,
                timeoutCts.Token).ConfigureAwait(false);
            // Drain leftover body (if any) so the connection can close cleanly under Connection: close.
            await response.Content.CopyToAsync(Stream.Null, timeoutCts.Token).ConfigureAwait(false);
            sw.Stop();

            var code = (int)response.StatusCode;
            var rtt = Math.Max(0, (long)Math.Round(sw.Elapsed.TotalMilliseconds));
            var ok = code >= minStatus && code <= maxStatus;

            return new ProbeResult
            {
                TimestampUtc = DateTimeOffset.UtcNow,
                Success = ok,
                RttMs = ok ? rtt : null,
                ResolvedIp = ipText,
                StatusText = ok
                    ? $"HTTP {code} {response.ReasonPhrase} ({method.Method}): time={rtt}ms"
                    : $"HTTP {code} {response.ReasonPhrase} (expected {minStatus}–{maxStatus})"
            };
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return new ProbeResult
            {
                TimestampUtc = DateTimeOffset.UtcNow,
                Success = false,
                ResolvedIp = ipText,
                StatusText = $"HTTP {uri.Host} timed out."
            };
        }
        catch (Exception ex)
        {
            return new ProbeResult
            {
                TimestampUtc = DateTimeOffset.UtcNow,
                Success = false,
                ResolvedIp = ipText,
                StatusText = $"HTTP error: {ex.GetBaseException().Message}"
            };
        }
    }
}
