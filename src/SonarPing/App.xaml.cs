using Microsoft.UI.Xaml;
using SonarPing.Services;

namespace SonarPing;

public partial class App : Application
{
    private Window? _window;
    private AppServices? _services;
    private readonly SingleInstanceGuard? _singleInstance;

    public App()
        : this(null)
    {
    }

    public App(SingleInstanceGuard? singleInstance)
    {
        _singleInstance = singleInstance;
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
        // Tracks placement; applies saved size/position on first Activated (after WinUI settles).
        mainWindow.RestoreAndTrackPlacement(Services.Settings);

        // Second launches signal this event; bring the existing window out of the tray.
        _singleInstance?.Listen(() =>
        {
            var dq = _window?.DispatcherQueue;
            if (dq is null)
            {
                return;
            }

            if (dq.HasThreadAccess)
            {
                Services.Main.BringToForeground();
            }
            else
            {
                dq.TryEnqueue(() => Services.Main.BringToForeground());
            }
        });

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
