using System.Net;
using System.Net.Sockets;
using SonarPing.Models;

namespace SonarPing.Services.Probes;

public interface IProbe
{
    ProbeType Type { get; }
    Task<ProbeResult> ExecuteAsync(HostConfig target, CancellationToken cancellationToken);
}

internal static class ProbeHelpers
{
    public static async Task<(IPAddress? Ip, string? Error)> ResolveAddressAsync(
        string hostOrIp,
        CancellationToken ct)
    {
        var trimmed = hostOrIp.Trim();
        if (IPAddress.TryParse(trimmed, out var parsed))
        {
            return (parsed, null);
        }

        try
        {
            var addresses = await Dns.GetHostAddressesAsync(trimmed, ct).ConfigureAwait(false);
            if (addresses.Length == 0)
            {
                return (null, $"DNS resolution returned no addresses for {trimmed}.");
            }

            // Prefer IPv4 when available for consistency with typical network tools.
            var v4 = addresses.FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork);
            return (v4 ?? addresses[0], null);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return (null, $"DNS resolution failed: {ex.Message}");
        }
    }

    public static string ExtractHostname(string addressOrUrl)
    {
        var trimmed = addressOrUrl.Trim();
        if (Uri.TryCreate(trimmed, UriKind.Absolute, out var uri) && !string.IsNullOrWhiteSpace(uri.Host))
        {
            return uri.Host;
        }

        if (Uri.TryCreate("https://" + trimmed, UriKind.Absolute, out var fallback) && !string.IsNullOrWhiteSpace(fallback.Host))
        {
            return fallback.Host;
        }

        return trimmed;
    }
}
