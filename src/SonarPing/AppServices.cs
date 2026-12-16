using Microsoft.UI.Dispatching;
using SonarPing.Data;
using SonarPing.Services;
using SonarPing.ViewModels;

namespace SonarPing;

/// <summary>
/// Simple composition root (no DI container).
/// </summary>
public sealed class AppServices : IAsyncDisposable
{
    public SqliteDb Db { get; }
    public SettingsRepository Settings { get; }
    public SampleRepository Samples { get; }
    public EventRepository Events { get; }
    public EventDetector Detector { get; }
    public PingService Ping { get; }
    public ExportService Export { get; }
    public NotificationService Notifications { get; }
    public TrayService Tray { get; }
    public ChartViewModel Chart { get; }
    public MainViewModel Main { get; }

    public AppServices(DispatcherQueue dispatcher)
    {
        Db = new SqliteDb();
        Db.Initialize();

        Settings = new SettingsRepository(Db);
        Samples = new SampleRepository(Db);
        Events = new EventRepository(Db);
        Detector = new EventDetector();
        Ping = new PingService(Samples, Events, Detector);
        Export = new ExportService(Samples, Events);
        Notifications = new NotificationService(Settings);
        Tray = new TrayService(Settings, Notifications);
        Chart = new ChartViewModel(Samples, Events);
        Main = new MainViewModel(
            Settings,
            Samples,
            Ping,
            Chart,
            Export,
            Notifications,
            Tray,
            dispatcher);

        var settings = Settings.Load();
        Settings.Save(settings);
        Detector.Configure(settings);
        Notifications.Initialize();
    }

    public async ValueTask DisposeAsync()
    {
        await Main.DisposeAsync();
        Db.Dispose();
    }
}
