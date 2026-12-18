using System.Diagnostics;
using System.Text.Json;
using SonarPing.Data;
using SonarPing.Models;

namespace SonarPing.Services;

/// <summary>
/// Persists application settings, layout, and host list in the local SQLite database
/// (%LocalAppData%\SonarPing\sonarping.db). JSON files are only used for host import/export.
/// </summary>
public sealed class SettingsService
{
    private const string AppSettingsKey = "AppSettings";

    private readonly object _gate = new();
    private readonly SqliteDb _db;
    private readonly SampleRepository _samples;
    private readonly string _legacyJsonPath;

    public AppSettings Current { get; private set; } = new();

    public SettingsService(SqliteDb db, SampleRepository samples)
    {
        _db = db;
        _samples = samples;
        _legacyJsonPath = Path.Combine(db.DataFolder, "settings.json");
    }

    public AppSettings LoadOrMigrate()
    {
        lock (_gate)
        {
            if (TryLoadFromSqlite(out var fromDb))
            {
                Normalize(fromDb);
                fromDb.ActiveWorkspacePath = null;
                Current = fromDb;
                return Current;
            }

            if (TryLoadFromLegacyJson(out var fromJson))
            {
                Normalize(fromJson);
                fromJson.ActiveWorkspacePath = null;
                Current = fromJson;
                SaveUnlocked(Current);
                ArchiveLegacyJson();
                return Current;
            }

            var migrated = MigrateFromStage1OrCreateDefault();
            Normalize(migrated);
            Current = migrated;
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
            settings.ActiveWorkspacePath = null;
            Current = settings;
            SaveUnlocked(settings);
        }
    }

    public async Task<HostsExportDocument> ImportHostsAsync(string path, CancellationToken ct = default)
    {
        var json = await File.ReadAllTextAsync(path, ct).ConfigureAwait(false);
        var document = JsonSerializer.Deserialize(json, AppJsonContext.Default.HostsExportDocument)
                       ?? new HostsExportDocument();

        foreach (var host in document.Hosts)
        {
            NormalizeHost(host, Current);
        }

        return document;
    }

    public async Task ExportHostsAsync(string path, IEnumerable<HostConfig> hosts, CancellationToken ct = default)
    {
        var document = new HostsExportDocument
        {
            SchemaVersion = 2,
            SavedAtUtc = DateTimeOffset.UtcNow.ToString("o"),
            Hosts = hosts.Select(h =>
            {
                var clone = h.Clone();
                NormalizeHost(clone, Current);
                return clone;
            }).ToList()
        };

        var json = JsonSerializer.Serialize(document, AppJsonContext.Default.HostsExportDocument);
        await File.WriteAllTextAsync(path, json, ct).ConfigureAwait(false);
    }

    private bool TryLoadFromSqlite(out AppSettings settings)
    {
        settings = new AppSettings();
        var json = _db.GetSetting(AppSettingsKey);
        if (string.IsNullOrWhiteSpace(json))
        {
            return false;
        }

        try
        {
            var loaded = JsonSerializer.Deserialize(json, AppJsonContext.Default.AppSettings);
            if (loaded is null)
            {
                return false;
            }

            settings = loaded;
            return true;
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Failed to read AppSettings from SQLite: {ex.Message}");
            return false;
        }
    }

    private bool TryLoadFromLegacyJson(out AppSettings settings)
    {
        settings = new AppSettings();
        if (!File.Exists(_legacyJsonPath))
        {
            return false;
        }

        try
        {
            var json = File.ReadAllText(_legacyJsonPath);
            var loaded = JsonSerializer.Deserialize(json, AppJsonContext.Default.AppSettings);
            if (loaded is null)
            {
                return false;
            }

            settings = loaded;
            return true;
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Failed to read legacy settings.json: {ex.Message}");
            return false;
        }
    }

    private void ArchiveLegacyJson()
    {
        try
        {
            if (!File.Exists(_legacyJsonPath))
            {
                return;
            }

            var bak = _legacyJsonPath + ".bak";
            if (File.Exists(bak))
            {
                File.Delete(bak);
            }

            File.Move(_legacyJsonPath, bak);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Failed to archive settings.json: {ex.Message}");
        }
    }

    private AppSettings MigrateFromStage1OrCreateDefault()
    {
        var migrated = new AppSettings();
        var legacy = _db.TryReadStage1Settings();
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

            _db.ClearSettingsTable();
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
        _samples.BackfillLegacyHostId(initialHost.Id.ToString("D"));
        return migrated;
    }

    private void SaveUnlocked(AppSettings settings)
    {
        try
        {
            settings.ActiveWorkspacePath = null;
            var json = JsonSerializer.Serialize(settings, AppJsonContext.Default.AppSettings);
            _db.SetSetting(AppSettingsKey, json);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Failed to save AppSettings to SQLite: {ex.Message}");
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
        settings.ActiveWorkspacePath = null;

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
        host.NormalizeProbeSettings();
    }
}
