using System.Diagnostics;
using System.Text.Json;
using SonarPing.Data;
using SonarPing.Models;

namespace SonarPing.Services;

/// <summary>
/// Persists application settings, layout, and default host list to
/// %LocalAppData%\SonarPing\settings.json using compile-time System.Text.Json source generation.
/// Also handles portable workspace profile files (.json) via File -> Open / Save / Save As.
/// </summary>
public sealed class JsonSettingsService
{
    private readonly object _gate = new();
    private readonly SqliteDb _db;
    private readonly SampleRepository _samples;

    public string SettingsFilePath { get; }

    public AppSettings Current { get; private set; } = new();

    public JsonSettingsService(SqliteDb db, SampleRepository samples)
    {
        _db = db;
        _samples = samples;
        SettingsFilePath = Path.Combine(db.DataFolder, "settings.json");
    }

    public AppSettings LoadOrMigrate()
    {
        lock (_gate)
        {
            if (File.Exists(SettingsFilePath))
            {
                try
                {
                    var json = File.ReadAllText(SettingsFilePath);
                    var loaded = JsonSerializer.Deserialize(json, AppJsonContext.Default.AppSettings);
                    if (loaded is not null)
                    {
                        Normalize(loaded);
                        Current = loaded;
                        _db.DropLegacySettingsTableIfExists();
                        return Current;
                    }
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"Failed to read settings.json: {ex.Message}");
                }
            }

            // First launch on Stage 2: migrate legacy Stage 1 SQLite settings table if present.
            var migrated = new AppSettings();
            var legacy = _db.TryReadLegacySettingsAndDrop();
            var initialHostAddress = "8.8.8.8";

            if (legacy is not null)
            {
                if (legacy.TryGetValue("Host", out var h) && !string.IsNullOrWhiteSpace(h))
                {
                    initialHostAddress = h.Trim();
                }

                if (legacy.TryGetValue("IntervalSeconds", out var iv) && int.TryParse(iv, out var ivVal))
                {
                    migrated.DefaultIntervalSeconds = Math.Clamp(ivVal, 1, 3600);
                }

                if (legacy.TryGetValue("TimeoutMs", out var to) && int.TryParse(to, out var toVal))
                {
                    migrated.DefaultTimeoutMs = Math.Clamp(toVal, 250, 30000);
                }

                if (legacy.TryGetValue("WarningThresholdMs", out var wt) && int.TryParse(wt, out var wtVal))
                {
                    migrated.DefaultWarningThresholdMs = Math.Clamp(wtVal, 1, 60000);
                }

                if (legacy.TryGetValue("MinimizeToTray", out var mtt) && bool.TryParse(mtt, out var mttVal))
                {
                    migrated.MinimizeToTray = mttVal;
                }

                if (legacy.TryGetValue("CloseToTray", out var ctt) && bool.TryParse(ctt, out var cttVal))
                {
                    migrated.CloseToTray = cttVal;
                }

                if (legacy.TryGetValue("NotifyOnOutage", out var noo) && bool.TryParse(noo, out var nooVal))
                {
                    migrated.NotifyOnOutage = nooVal;
                }

                if (legacy.TryGetValue("NotifyOnRecovery", out var nor) && bool.TryParse(nor, out var norVal))
                {
                    migrated.NotifyOnRecovery = norVal;
                }

                if (legacy.TryGetValue("ShownCloseToTrayTip", out var tip) && bool.TryParse(tip, out var tipVal))
                {
                    migrated.ShownCloseToTrayTip = tipVal;
                }
            }

            var initialHost = new HostConfig
            {
                Id = Guid.NewGuid(),
                DisplayName = initialHostAddress,
                Address = initialHostAddress,
                ProbeType = ProbeType.Icmp,
                IntervalSeconds = migrated.DefaultIntervalSeconds,
                TimeoutMs = migrated.DefaultTimeoutMs,
                WarningThresholdMs = migrated.DefaultWarningThresholdMs,
                IsEnabled = true,
                IsCharted = true
            };

            migrated.Hosts.Add(initialHost);
            Normalize(migrated);
            Current = migrated;

            // Link any Stage 1 samples to this migrated host so existing chart history appears immediately.
            _samples.BackfillLegacyHostId(initialHost.Id.ToString("D"));
            SaveUnlocked(Current);
            return Current;
        }
    }

    public void Save()
    {
        lock (_gate)
        {
            SaveUnlocked(Current);
        }
    }

    public void Save(AppSettings settings)
    {
        lock (_gate)
        {
            Normalize(settings);
            Current = settings;
            SaveUnlocked(settings);
        }
    }

    public async Task<WorkspaceProfile> LoadWorkspaceAsync(string path, CancellationToken ct = default)
    {
        var json = await File.ReadAllTextAsync(path, ct).ConfigureAwait(false);
        var profile = JsonSerializer.Deserialize(json, AppJsonContext.Default.WorkspaceProfile)
                      ?? new WorkspaceProfile();

        foreach (var host in profile.Hosts)
        {
            NormalizeHost(host, Current);
        }

        return profile;
    }

    public async Task SaveWorkspaceAsync(string path, IEnumerable<HostConfig> hosts, CancellationToken ct = default)
    {
        var profile = new WorkspaceProfile
        {
            SchemaVersion = 2,
            SavedAtUtc = DateTimeOffset.UtcNow.ToString("o"),
            Hosts = hosts.Select(h => h.Clone()).ToList()
        };

        var json = JsonSerializer.Serialize(profile, AppJsonContext.Default.WorkspaceProfile);
        await File.WriteAllTextAsync(path, json, ct).ConfigureAwait(false);
    }

    private void SaveUnlocked(AppSettings settings)
    {
        try
        {
            var dir = Path.GetDirectoryName(SettingsFilePath);
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }

            var json = JsonSerializer.Serialize(settings, AppJsonContext.Default.AppSettings);
            var tempPath = SettingsFilePath + ".tmp";
            File.WriteAllText(tempPath, json);
            File.Move(tempPath, SettingsFilePath, overwrite: true);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Failed to save settings.json: {ex.Message}");
        }
    }

    private static void Normalize(AppSettings settings)
    {
        settings.DefaultIntervalSeconds = Math.Clamp(settings.DefaultIntervalSeconds, 1, 3600);
        settings.DefaultTimeoutMs = Math.Clamp(settings.DefaultTimeoutMs, 250, 30000);
        settings.DefaultWarningThresholdMs = Math.Clamp(settings.DefaultWarningThresholdMs, 1, 60000);
        settings.LeftPaneWidth = Math.Clamp(settings.LeftPaneWidth, 180, 560);
        settings.DiagnosticsPaneHeight = Math.Clamp(settings.DiagnosticsPaneHeight, 110, 520);
        settings.DefaultChartHeight = Math.Clamp(settings.DefaultChartHeight, 140, 480);

        if (settings.AppTheme is not ("System" or "Light" or "Dark"))
        {
            settings.AppTheme = "System";
        }

        settings.Hosts ??= new List<HostConfig>();
        foreach (var host in settings.Hosts)
        {
            NormalizeHost(host, settings);
        }
    }

    public static void NormalizeHost(HostConfig host, AppSettings defaults)
    {
        if (host.Id == Guid.Empty)
        {
            host.Id = Guid.NewGuid();
        }

        host.Address = string.IsNullOrWhiteSpace(host.Address) ? "8.8.8.8" : host.Address.Trim();
        host.DisplayName = string.IsNullOrWhiteSpace(host.DisplayName) ? host.Address : host.DisplayName.Trim();
        host.IntervalSeconds = Math.Clamp(host.IntervalSeconds <= 0 ? defaults.DefaultIntervalSeconds : host.IntervalSeconds, 1, 3600);
        host.TimeoutMs = Math.Clamp(host.TimeoutMs <= 0 ? defaults.DefaultTimeoutMs : host.TimeoutMs, 250, 30000);
        host.WarningThresholdMs = Math.Clamp(host.WarningThresholdMs <= 0 ? defaults.DefaultWarningThresholdMs : host.WarningThresholdMs, 1, 60000);
    }
}
