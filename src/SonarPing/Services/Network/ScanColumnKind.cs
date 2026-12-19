using SonarPing.Models;

namespace SonarPing.Services.Network;

public enum ScanColumnKind
{
    Icmp,
    Ssh,
    Telnet,
    Dns,
    Http,
    Https,
    Smb,
    Rdp,
    Ntp,
    Snmp
}

public static class ScanColumnInfo
{
    public static IReadOnlyList<ScanColumnKind> All { get; } =
    [
        ScanColumnKind.Icmp,
        ScanColumnKind.Ssh,
        ScanColumnKind.Telnet,
        ScanColumnKind.Dns,
        ScanColumnKind.Http,
        ScanColumnKind.Https,
        ScanColumnKind.Smb,
        ScanColumnKind.Rdp,
        ScanColumnKind.Ntp,
        ScanColumnKind.Snmp
    ];

    public static string Header(ScanColumnKind kind) => kind switch
    {
        ScanColumnKind.Icmp => "ICMP",
        ScanColumnKind.Ssh => "SSH:22",
        ScanColumnKind.Telnet => "Telnet:23",
        ScanColumnKind.Dns => "DNS:53",
        ScanColumnKind.Http => "HTTP:80",
        ScanColumnKind.Https => "HTTPS:443",
        ScanColumnKind.Smb => "SMB:445",
        ScanColumnKind.Rdp => "RDP:3389",
        ScanColumnKind.Ntp => "NTP:123",
        ScanColumnKind.Snmp => "SNMP",
        _ => kind.ToString()
    };

    public static HostConfig CreateHostPreset(string ip, ScanColumnKind kind, AppSettings defaults)
    {
        var host = new HostConfig
        {
            Id = Guid.NewGuid(),
            Address = ip,
            DisplayName = ip,
            IntervalSeconds = defaults.DefaultIntervalSeconds,
            TimeoutMs = defaults.DefaultTimeoutMs,
            WarningThresholdMs = defaults.DefaultWarningThresholdMs,
            IsEnabled = true,
            IsCharted = true
        };

        switch (kind)
        {
            case ScanColumnKind.Icmp:
                host.ProbeType = ProbeType.Icmp;
                break;
            case ScanColumnKind.Ssh:
                host.ProbeType = ProbeType.Ssh;
                host.Port = 22;
                break;
            case ScanColumnKind.Telnet:
                host.ProbeType = ProbeType.Telnet;
                host.Port = 23;
                break;
            case ScanColumnKind.Dns:
                host.ProbeType = ProbeType.Dns;
                host.Port = 53;
                host.QueryName = "google.com";
                host.DnsRecordType = "A";
                break;
            case ScanColumnKind.Http:
                host.ProbeType = ProbeType.Http;
                host.Address = $"http://{ip}/";
                host.DisplayName = ip;
                break;
            case ScanColumnKind.Https:
                host.ProbeType = ProbeType.Http;
                host.Address = $"https://{ip}/";
                host.DisplayName = ip;
                host.HttpIgnoreTlsErrors = true;
                break;
            case ScanColumnKind.Smb:
                host.ProbeType = ProbeType.Tcp;
                host.Port = 445;
                break;
            case ScanColumnKind.Rdp:
                host.ProbeType = ProbeType.Tcp;
                host.Port = 3389;
                break;
            case ScanColumnKind.Ntp:
                host.ProbeType = ProbeType.Ntp;
                host.Port = 123;
                break;
            case ScanColumnKind.Snmp:
                host.ProbeType = ProbeType.SnmpV2c;
                host.Port = 161;
                host.SnmpCommunity = "public";
                break;
        }

        host.NormalizeProbeSettings();
        return host;
    }

    public static bool MatchesExisting(HostConfig existing, string ip, ScanColumnKind kind)
    {
        var preset = CreateHostPreset(ip, kind, new AppSettings());
        if (existing.ProbeType != preset.ProbeType)
        {
            return false;
        }

        if (kind is ScanColumnKind.Http or ScanColumnKind.Https)
        {
            return string.Equals(existing.Address.TrimEnd('/'), preset.Address.TrimEnd('/'), StringComparison.OrdinalIgnoreCase)
                || (Uri.TryCreate(existing.Address, UriKind.Absolute, out var u)
                    && string.Equals(u.Host, ip, StringComparison.OrdinalIgnoreCase)
                    && ((kind == ScanColumnKind.Http && u.Scheme == "http")
                        || (kind == ScanColumnKind.Https && u.Scheme == "https")));
        }

        var existingIp = existing.Address.Trim();
        if (!string.Equals(existingIp, ip, StringComparison.OrdinalIgnoreCase))
        {
            // Allow hostname mismatch only on exact IP string for scan adds.
            return false;
        }

        if (preset.Port is int p && existing.EffectivePort != p)
        {
            return false;
        }

        return true;
    }
}
