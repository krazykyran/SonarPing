using System.Diagnostics;
using Microsoft.UI.Windowing;
using SonarPing.ViewModels;
using WinRT.Interop;

namespace SonarPing.Services;

/// <summary>
/// System tray + minimize/close-to-tray using Win32 Shell_NotifyIcon.
/// </summary>
public sealed class TrayService : IDisposable
{
    private readonly SettingsService _settings;
    private readonly NotificationService _notifications;
    private MainWindow? _window;
    private MainViewModel? _viewModel;
    private Win32TrayIcon? _tray;
    private SubclassProc? _subclassProc;
    private bool _exitRequested;
    private bool _disposed;
    private bool _isHiddenToTray;
    private DateTimeOffset? _lastAlertUtc;

    private const int IdOpen = 1001;
    private const int IdToggle = 1002;
    private const int IdExit = 1003;

    public TrayService(SettingsService settings, NotificationService notifications)
    {
        _settings = settings;
        _notifications = notifications;
    }

    public bool IsExitRequested => _exitRequested;

    public event EventHandler<DateTimeOffset>? JumpToTimeRequested;

    public void Attach(MainWindow window, MainViewModel viewModel)
    {
        _window = window;
        _viewModel = viewModel;

        _notifications.BalloonFallback = ShowBalloon;
        // Outage/recovery balloons only when the window is closed/minimized to the tray.
        _notifications.ShouldSilence = () => !_isHiddenToTray;
        window.AppWindow.Closing += OnClosing;
        window.AppWindow.Changed += OnAppWindowChanged;

        try
        {
            var hwnd = WindowNative.GetWindowHandle(window);
            _tray = new Win32TrayIcon(hwnd, "SonarPing");
            InstallSubclass(hwnd);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Tray attach failed: {ex.Message}");
            _tray = null;
        }
    }

    public void ShowWindow()
    {
        if (_window is null)
        {
            return;
        }

        try
        {
            if (_window.AppWindow.Presenter is OverlappedPresenter presenter
                && presenter.State == OverlappedPresenterState.Minimized)
            {
                presenter.Restore();
            }

            _window.AppWindow.Show();
            _isHiddenToTray = false;
            _window.Activate();

            var hwnd = WindowNative.GetWindowHandle(_window);
            ShowWindowApi(hwnd, 9 /*SW_RESTORE*/);
            SetForegroundWindow(hwnd);

            if (_lastAlertUtc is DateTimeOffset ts)
            {
                _lastAlertUtc = null;
                JumpToTimeRequested?.Invoke(this, ts);
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"ShowWindow failed: {ex.Message}");
        }
    }

    public void HideToTray(bool showTip = false)
    {
        try
        {
            _window?.AppWindow.Hide();
            _isHiddenToTray = true;
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"HideToTray failed: {ex.Message}");
            return;
        }

        if (!showTip || _settings.Current.ShownCloseToTrayTip)
        {
            return;
        }

        ShowBalloon("SonarPing", "SonarPing is still running in the tray.");
        _settings.Current.ShownCloseToTrayTip = true;
        _settings.Save();
    }

    public void RequestExit()
    {
        _exitRequested = true;
        DisposeTray();
        try
        {
            _window?.Close();
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Exit close failed: {ex.Message}");
        }
    }

    public void ShowBalloon(string title, string body)
    {
        try
        {
            _tray?.ShowBalloon(title, body);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Tray balloon failed: {ex.Message}");
        }
    }

    public void RememberAlert(DateTimeOffset timestampUtc) => _lastAlertUtc = timestampUtc;

    private void InstallSubclass(nint hwnd)
    {
        _subclassProc = SubclassWndProc;
        if (!SetWindowSubclass(hwnd, _subclassProc, 1, 0))
        {
            Debug.WriteLine("SetWindowSubclass failed.");
        }
    }

    private nint SubclassWndProc(nint hWnd, uint msg, nint wParam, nint lParam, nint subclassId, nint refData)
    {
        if (msg == Win32TrayIcon.WmTrayCallback)
        {
            var mouseMsg = (int)lParam;
            if (mouseMsg is Win32TrayIcon.WmLButtonUp
                or Win32TrayIcon.WmLButtonDblClk
                or Win32TrayIcon.WmBalloonUserClick)
            {
                InvokeOnUi(ShowWindow);
            }
            else if (mouseMsg == Win32TrayIcon.WmRButtonUp)
            {
                InvokeOnUi(ShowContextMenu);
            }

            return nint.Zero;
        }

        return DefSubclassProc(hWnd, msg, wParam, lParam);
    }

    private void ShowContextMenu()
    {
        if (_window is null || _viewModel is null)
        {
            return;
        }

        try
        {
            var hwnd = WindowNative.GetWindowHandle(_window);
            var menu = CreatePopupMenu();
            AppendMenu(menu, 0, IdOpen, "Open SonarPing");
            AppendMenu(menu, 0, IdToggle, _viewModel.IsRunning ? "Stop All" : "Start All");
            AppendMenu(menu, 0x800 /*MF_SEPARATOR*/, 0, string.Empty);
            AppendMenu(menu, 0, IdExit, "Exit");

            GetCursorPos(out var pt);
            SetForegroundWindow(hwnd);
            var cmd = (int)TrackPopupMenu(menu, 0x0102, pt.X, pt.Y, 0, hwnd, nint.Zero);
            PostMessage(hwnd, 0 /*WM_NULL*/, nint.Zero, nint.Zero);
            DestroyMenu(menu);

            switch (cmd)
            {
                case IdOpen:
                    ShowWindow();
                    break;
                case IdToggle:
                    ToggleMonitoring();
                    break;
                case IdExit:
                    RequestExit();
                    break;
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Context menu failed: {ex.Message}");
        }
    }

    private async void ToggleMonitoring()
    {
        if (_viewModel is null)
        {
            return;
        }

        try
        {
            if (_viewModel.ToggleMonitoringCommand.CanExecute(null))
            {
                await _viewModel.ToggleMonitoringCommand.ExecuteAsync(null);
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Tray toggle failed: {ex.Message}");
        }
    }

    private void InvokeOnUi(Action action)
    {
        var dq = _window?.DispatcherQueue;
        if (dq is null || dq.HasThreadAccess)
        {
            action();
            return;
        }

        dq.TryEnqueue(() => action());
    }

    private void OnClosing(AppWindow sender, AppWindowClosingEventArgs args)
    {
        if (_exitRequested || !_settings.Current.CloseToTray)
        {
            return;
        }

        args.Cancel = true;
        HideToTray(showTip: true);
    }

    private void OnAppWindowChanged(AppWindow sender, AppWindowChangedEventArgs args)
    {
        if (args.DidVisibilityChange && sender.IsVisible)
        {
            _isHiddenToTray = false;
        }

        if (!args.DidPresenterChange || _exitRequested || !_settings.Current.MinimizeToTray)
        {
            return;
        }

        if (sender.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Minimized })
        {
            HideToTray();
        }
    }

    private void DisposeTray()
    {
        if (_window is not null && _subclassProc is not null)
        {
            try
            {
                var hwnd = WindowNative.GetWindowHandle(_window);
                RemoveWindowSubclass(hwnd, _subclassProc, 1);
            }
            catch
            {
                // Ignore subclass removal races.
            }

            _subclassProc = null;
        }

        _tray?.Dispose();
        _tray = null;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;

        if (_window is not null)
        {
            _window.AppWindow.Closing -= OnClosing;
            _window.AppWindow.Changed -= OnAppWindowChanged;
        }

        if (_notifications.BalloonFallback == ShowBalloon)
        {
            _notifications.BalloonFallback = null;
        }

        _notifications.ShouldSilence = null;
        DisposeTray();
    }

    private delegate nint SubclassProc(nint hWnd, uint msg, nint wParam, nint lParam, nint subclassId, nint refData);

    [System.Runtime.InteropServices.DllImport("comctl32.dll", SetLastError = true)]
    private static extern bool SetWindowSubclass(nint hWnd, SubclassProc pfnSubclass, nint uIdSubclass, nint dwRefData);

    [System.Runtime.InteropServices.DllImport("comctl32.dll", SetLastError = true)]
    private static extern bool RemoveWindowSubclass(nint hWnd, SubclassProc pfnSubclass, nint uIdSubclass);

    [System.Runtime.InteropServices.DllImport("comctl32.dll")]
    private static extern nint DefSubclassProc(nint hWnd, uint msg, nint wParam, nint lParam);

    [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private static extern nint CreatePopupMenu();

    [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private static extern bool AppendMenu(nint hMenu, int uFlags, int uIDNewItem, string lpNewItem);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool DestroyMenu(nint hMenu);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern nint TrackPopupMenu(nint hMenu, uint uFlags, int x, int y, int nReserved, nint hWnd, nint prcRect);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool PostMessage(nint hWnd, uint msg, nint wParam, nint lParam);

    [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "ShowWindow")]
    private static extern bool ShowWindowApi(nint hWnd, int nCmdShow);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool GetCursorPos(out Point pt);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(nint hWnd);

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct Point
    {
        public int X;
        public int Y;
    }
}
