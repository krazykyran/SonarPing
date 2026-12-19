using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using SonarPing.Data;
using SonarPing.Models;

namespace SonarPing.Services;

/// <summary>
/// Persists application settings as SQLite key/value rows and hosts in the <c>hosts</c> table.
/// JSON files are only used for host import/export. Migrates legacy <c>AppSettings</c> blob
/// and Stage 1 / settings.json profiles on first load.
/// </summary>
public sealed class SettingsService
{
    public const string ProfileSchemaVersion = "3";
    private const string LegacyBlobKey = "AppSettings";
    private const string ProfileSchemaKey = "ProfileSchema";

    private readonly object _gate = new();
    private readonly SqliteDb _db;
    private readonly HostRepository _hosts;
    private readonly SampleRepository _samples;
    private readonly string _legacyJsonPath;

    public AppSettings Current { get; private set; } = new();

    public SettingsService(SqliteDb db, HostRepository hosts, SampleRepository samples)
    {
        _db = db;
        _hosts = hosts;
        _samples = samples;
        _legacyJsonPath = Path.Combine(db.DataFolder, "settings.json");
    }

    public AppSettings LoadOrMigrate()
    {
        lock (_gate)
        {
            MigrateLegacyBlobIfPresent();

            if (TryLoadProfile(out var fromProfile))
            {
                Normalize(fromProfile);
                fromProfile.ActiveWorkspacePath = null;
                Current = fromProfile;
                // Rewrite once so any missing scalar keys are filled with defaults.
                SaveUnlocked(Current);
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

    private void MigrateLegacyBlobIfPresent()
    {
        var json = _db.GetSetting(LegacyBlobKey);
        if (string.IsNullOrWhiteSpace(json))
        {
            return;
        }

        try
        {
            var map = _db.GetAllSettings();
            var existingHosts = _hosts.GetAll();
            var alreadyOnKvProfile = map.ContainsKey(ProfileSchemaKey) || map.ContainsKey("AppTheme");

            // Older EXEs (pre hosts-table) may rewrite a stale AppSettings blob with a
            // default/single host. Never let that wipe a populated hosts table.
            if (alreadyOnKvProfile || existingHosts.Count > 0)
            {
                _db.DeleteSetting(LegacyBlobKey);
                Debug.WriteLine(
                    "Discarded stale AppSettings blob; keeping existing settings KV / hosts table.");
                return;
            }

            var loaded = JsonSerializer.Deserialize(json, AppJsonContext.Default.AppSettings);
            if (loaded is null)
            {
                return;
            }

            Normalize(loaded);
            loaded.ActiveWorkspacePath = null;
            SaveUnlocked(loaded);
            _db.DeleteSetting(LegacyBlobKey);
            Debug.WriteLine("Migrated AppSettings JSON blob to settings KV + hosts table.");
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Failed to migrate AppSettings blob: {ex.Message}");
        }
    }

    private bool TryLoadProfile(out AppSettings settings)
    {
        settings = new AppSettings();
        var map = _db.GetAllSettings();
        var hostRows = _hosts.GetAll();
        var hasProfile = map.ContainsKey(ProfileSchemaKey)
                         || map.ContainsKey("AppTheme")
                         || hostRows.Count > 0;
        if (!hasProfile)
        {
            return false;
        }

        // Ignore leftover blob key if somehow still present alongside profile keys.
        map.Remove(LegacyBlobKey);

        settings.AppTheme = GetString(map, "AppTheme", settings.AppTheme);
        settings.MinimizeToTray = GetBool(map, "MinimizeToTray", settings.MinimizeToTray);
        settings.CloseToTray = GetBool(map, "CloseToTray", settings.CloseToTray);
        settings.NotifyOnOutage = GetBool(map, "NotifyOnOutage", settings.NotifyOnOutage);
        settings.NotifyOnRecovery = GetBool(map, "NotifyOnRecovery", settings.NotifyOnRecovery);
        settings.ShownCloseToTrayTip = GetBool(map, "ShownCloseToTrayTip", settings.ShownCloseToTrayTip);
        settings.DefaultIntervalSeconds = GetInt(map, "DefaultIntervalSeconds", settings.DefaultIntervalSeconds);
        settings.DefaultTimeoutMs = GetInt(map, "DefaultTimeoutMs", settings.DefaultTimeoutMs);
        settings.DefaultWarningThresholdMs = GetInt(map, "DefaultWarningThresholdMs", settings.DefaultWarningThresholdMs);
        settings.IsLeftPaneVisible = GetBool(map, "IsLeftPaneVisible", settings.IsLeftPaneVisible);
        settings.LeftPaneWidth = GetDouble(map, "LeftPaneWidth", settings.LeftPaneWidth);
        settings.IsDiagnosticsPaneVisible = GetBool(map, "IsDiagnosticsPaneVisible", settings.IsDiagnosticsPaneVisible);
        settings.DiagnosticsPaneHeight = GetDouble(map, "DiagnosticsPaneHeight", settings.DiagnosticsPaneHeight);
        settings.IsToolbarVisible = GetBool(map, "IsToolbarVisible", settings.IsToolbarVisible);
        settings.IsStatusBarVisible = GetBool(map, "IsStatusBarVisible", settings.IsStatusBarVisible);
        settings.DefaultChartHeight = GetDouble(map, "DefaultChartHeight", settings.DefaultChartHeight);
        settings.WindowX = GetNullableInt(map, "WindowX");
        settings.WindowY = GetNullableInt(map, "WindowY");
        settings.WindowWidth = GetInt(map, "WindowWidth", settings.WindowWidth);
        settings.WindowHeight = GetInt(map, "WindowHeight", settings.WindowHeight);
        settings.WindowMaximized = GetBool(map, "WindowMaximized", settings.WindowMaximized);
        settings.ActiveWorkspacePath = null;
        settings.Hosts = hostRows.ToList();
        return true;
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
            WriteScalar(ProfileSchemaKey, ProfileSchemaVersion);
            WriteScalar("AppTheme", settings.AppTheme);
            WriteScalar("MinimizeToTray", settings.MinimizeToTray);
            WriteScalar("CloseToTray", settings.CloseToTray);
            WriteScalar("NotifyOnOutage", settings.NotifyOnOutage);
            WriteScalar("NotifyOnRecovery", settings.NotifyOnRecovery);
            WriteScalar("ShownCloseToTrayTip", settings.ShownCloseToTrayTip);
            WriteScalar("DefaultIntervalSeconds", settings.DefaultIntervalSeconds);
            WriteScalar("DefaultTimeoutMs", settings.DefaultTimeoutMs);
            WriteScalar("DefaultWarningThresholdMs", settings.DefaultWarningThresholdMs);
            WriteScalar("IsLeftPaneVisible", settings.IsLeftPaneVisible);
            WriteScalar("LeftPaneWidth", settings.LeftPaneWidth);
            WriteScalar("IsDiagnosticsPaneVisible", settings.IsDiagnosticsPaneVisible);
            WriteScalar("DiagnosticsPaneHeight", settings.DiagnosticsPaneHeight);
            WriteScalar("IsToolbarVisible", settings.IsToolbarVisible);
            WriteScalar("IsStatusBarVisible", settings.IsStatusBarVisible);
            WriteScalar("DefaultChartHeight", settings.DefaultChartHeight);
            WriteNullableInt("WindowX", settings.WindowX);
            WriteNullableInt("WindowY", settings.WindowY);
            WriteScalar("WindowWidth", settings.WindowWidth);
            WriteScalar("WindowHeight", settings.WindowHeight);
            WriteScalar("WindowMaximized", settings.WindowMaximized);

            _hosts.ReplaceAll(settings.Hosts);
            _db.DeleteSetting(LegacyBlobKey);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Failed to save settings profile to SQLite: {ex.Message}");
        }
    }

    private void WriteScalar(string key, string value) => _db.SetSetting(key, value);

    private void WriteScalar(string key, bool value) =>
        _db.SetSetting(key, value ? "true" : "false");

    private void WriteScalar(string key, int value) =>
        _db.SetSetting(key, value.ToString(CultureInfo.InvariantCulture));

    private void WriteScalar(string key, double value) =>
        _db.SetSetting(key, value.ToString(CultureInfo.InvariantCulture));

    private void WriteNullableInt(string key, int? value)
    {
        if (value is null)
        {
            _db.DeleteSetting(key);
        }
        else
        {
            WriteScalar(key, value.Value);
        }
    }

    private static string GetString(Dictionary<string, string> map, string key, string fallback) =>
        map.TryGetValue(key, out var v) && !string.IsNullOrWhiteSpace(v) ? v : fallback;

    private static bool GetBool(Dictionary<string, string> map, string key, bool fallback) =>
        map.TryGetValue(key, out var v) && bool.TryParse(v, out var parsed) ? parsed : fallback;

    private static int GetInt(Dictionary<string, string> map, string key, int fallback) =>
        map.TryGetValue(key, out var v) && int.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed)
            ? parsed
            : fallback;

    private static double GetDouble(Dictionary<string, string> map, string key, double fallback) =>
        map.TryGetValue(key, out var v) && double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed)
            ? parsed
            : fallback;

    private static int? GetNullableInt(Dictionary<string, string> map, string key) =>
        map.TryGetValue(key, out var v) && int.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed)
            ? parsed
            : null;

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
