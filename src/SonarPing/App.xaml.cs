using Microsoft.UI.Xaml;

namespace SonarPing;

public partial class App : Application
{
    private Window? _window;
    private AppServices? _services;

    public App()
    {
        SQLitePCL.Batteries_V2.Init();
        InitializeComponent();
    }

    public static AppServices Services =>
        ((App)Current)._services
        ?? throw new InvalidOperationException("App services not initialized.");

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        _window = new MainWindow();
        _services = new AppServices(_window.DispatcherQueue);
        var mainWindow = (MainWindow)_window;
        mainWindow.NavigateToMain(Services.Main);
        Services.Main.AttachWindow(_window);
        mainWindow.RestoreAndTrackPlacement(Services.Settings);
        _window.Activate();

        _window.Closed += async (_, _) =>
        {
            if (_services is not null)
            {
                await _services.DisposeAsync();
                _services = null;
            }
        };
    }
}
