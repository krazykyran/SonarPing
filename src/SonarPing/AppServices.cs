using Microsoft.UI.Dispatching;
using SonarPing.Data;
using SonarPing.Services;
using SonarPing.Services.Probes;
using SonarPing.ViewModels;

namespace SonarPing;

/// <summary>
/// Simple composition root (no DI container).
/// </summary>
public sealed class AppServices : IAsyncDisposable
{
    public SqliteDb Db { get; }
    public SampleRepository Samples { get; }
    public DiagnosticsRepository DiagnosticsRepo { get; }
    public HostRepository Hosts { get; }
    public SettingsService Settings { get; }
    public ProbeFactory Probes { get; }
    public MonitorCoordinator Coordinator { get; }
    public ChartTimelineCoordinator Timeline { get; }
    public ExportService Export { get; }
    public NotificationService Notifications { get; }
    public TrayService Tray { get; }
    public MainViewModel Main { get; }

    public AppServices(DispatcherQueue dispatcher)
    {
        Db = new SqliteDb();
        Db.Initialize();

        Samples = new SampleRepository(Db);
        DiagnosticsRepo = new DiagnosticsRepository(Db);
        Hosts = new HostRepository(Db);
        Settings = new SettingsService(Db, Hosts, Samples);
        Settings.LoadOrMigrate();

        Probes = new ProbeFactory();
        Coordinator = new MonitorCoordinator(Samples, DiagnosticsRepo, Probes);
        Timeline = new ChartTimelineCoordinator();
        Export = new ExportService(Samples);
        Notifications = new NotificationService(Settings);
        Tray = new TrayService(Settings, Notifications);

        Main = new MainViewModel(
            Db,
            Settings,
            Samples,
            DiagnosticsRepo,
            Coordinator,
            Timeline,
            Export,
            Notifications,
            Tray,
            dispatcher);

        Notifications.Initialize();
    }

    public async ValueTask DisposeAsync()
    {
        await Main.DisposeAsync();
        Db.Dispose();
    }
}
