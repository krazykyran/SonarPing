using Microsoft.UI.Dispatching;
using SonarPing.Data;
using SonarPing.Services;
using SonarPing.ViewModels;

namespace SonarPing;

/// <summary>
/// Simple composition root for stage 0 (no DI container).
/// </summary>
public sealed class AppServices : IAsyncDisposable
{
    public SqliteDb Db { get; }
    public SettingsRepository Settings { get; }
    public SampleRepository Samples { get; }
    public EventRepository Events { get; }
    public EventDetector Detector { get; }
    public PingService Ping { get; }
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
        Chart = new ChartViewModel(Samples, Events);
        Main = new MainViewModel(Settings, Samples, Ping, Chart, dispatcher);

        var settings = Settings.Load();
        Settings.Save(settings);
        Detector.Configure(settings);
    }

    public async ValueTask DisposeAsync()
    {
        await Main.DisposeAsync();
        Db.Dispose();
    }
}
