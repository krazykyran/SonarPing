using System.Diagnostics;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Windows.Graphics;

namespace SonarPing.Services;

/// <summary>
/// Restores and persists main-window size, position, and maximized state into <see cref="Models.AppSettings"/>.
/// </summary>
public sealed class WindowPlacementTracker : IDisposable
{
    private const int DefaultWidth = 1280;
    private const int DefaultHeight = 840;
    private const int MinWidth = 640;
    private const int MinHeight = 480;

    private readonly Window _window;
    private readonly SettingsService _settings;
    private readonly DispatcherQueueTimer _debounce;
    private bool _disposed;
    private bool _suspendTracking;
    private bool _restored;

    // Last known normal placement (kept even while hidden to tray).
    private int? _lastX;
    private int? _lastY;
    private int _lastWidth = DefaultWidth;
    private int _lastHeight = DefaultHeight;
    private bool _lastMaximized;

    public WindowPlacementTracker(Window window, SettingsService settings)
    {
        _window = window;
        _settings = settings;
        _debounce = window.DispatcherQueue.CreateTimer();
        _debounce.Interval = TimeSpan.FromMilliseconds(400);
        _debounce.IsRepeating = false;
        _debounce.Tick += (_, _) => PersistFromCache();

        var s = settings.Current;
        _lastX = s.WindowX;
        _lastY = s.WindowY;
        _lastWidth = s.WindowWidth > 0 ? s.WindowWidth : DefaultWidth;
        _lastHeight = s.WindowHeight > 0 ? s.WindowHeight : DefaultHeight;
        _lastMaximized = s.WindowMaximized;

        _window.AppWindow.Changed += OnAppWindowChanged;
        _window.Closed += OnClosed;
        // WinUI often finalizes the default placement during Activate; restore after that.
        _window.Activated += OnActivatedOnce;
    }

    private void OnActivatedOnce(object sender, WindowActivatedEventArgs args)
    {
        _window.Activated -= OnActivatedOnce;
        if (!_restored)
        {
            Restore();
        }
    }

    public void Restore()
    {
        _restored = true;
        _suspendTracking = true;
        try
        {
            var width = Math.Clamp(_lastWidth, MinWidth, 10000);
            var height = Math.Clamp(_lastHeight, MinHeight, 10000);
            var hasPosition = _lastX is not null && _lastY is not null;
            var x = _lastX ?? 0;
            var y = _lastY ?? 0;

            if (hasPosition && !IsPointNearAnyDisplay(x, y))
            {
                Debug.WriteLine($"Saved window position ({x},{y}) is off-screen; keeping size only.");
                hasPosition = false;
            }

            if (hasPosition)
            {
                _window.AppWindow.MoveAndResize(new RectInt32(x, y, width, height));
            }
            else
            {
                _window.AppWindow.Resize(new SizeInt32(width, height));
            }

            if (_lastMaximized && _window.AppWindow.Presenter is OverlappedPresenter presenter)
            {
                presenter.Maximize();
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Window restore failed: {ex.Message}");
            try
            {
                _window.AppWindow.Resize(new SizeInt32(DefaultWidth, DefaultHeight));
            }
            catch
            {
                // Ignore fallback failures.
            }
        }
        finally
        {
            _suspendTracking = false;
        }
    }

    private void OnAppWindowChanged(AppWindow sender, AppWindowChangedEventArgs args)
    {
        if (_suspendTracking || _disposed)
        {
            return;
        }

        if (!args.DidSizeChange && !args.DidPositionChange && !args.DidPresenterChange && !args.DidVisibilityChange)
        {
            return;
        }

        CaptureFromWindow(sender);

        if (sender.IsVisible
            && sender.Presenter is not OverlappedPresenter { State: OverlappedPresenterState.Minimized })
        {
            _debounce.Stop();
            _debounce.Start();
        }
    }

    private void CaptureFromWindow(AppWindow appWindow)
    {
        try
        {
            if (appWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Maximized })
            {
                _lastMaximized = true;
                return;
            }

            if (appWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Minimized }
                || !appWindow.IsVisible)
            {
                // Keep prior normal bounds; do not read minimized/hidden geometry.
                return;
            }

            var pos = appWindow.Position;
            var size = appWindow.Size;
            if (size.Width >= MinWidth && size.Height >= MinHeight)
            {
                _lastX = pos.X;
                _lastY = pos.Y;
                _lastWidth = size.Width;
                _lastHeight = size.Height;
                _lastMaximized = false;
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Window capture failed: {ex.Message}");
        }
    }

    private void OnClosed(object sender, WindowEventArgs args) => PersistFromCache();

    private void PersistFromCache()
    {
        if (_disposed)
        {
            return;
        }

        try
        {
            var s = _settings.Current;
            s.WindowX = _lastX;
            s.WindowY = _lastY;
            s.WindowWidth = _lastWidth;
            s.WindowHeight = _lastHeight;
            s.WindowMaximized = _lastMaximized;
            _settings.Save(s);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Window persist failed: {ex.Message}");
        }
    }

    /// <summary>
    /// True if (x,y) is inside or within a generous margin of any display work area
    /// (handles secondary monitors and slight DPI/chrome offsets).
    /// </summary>
    private static bool IsPointNearAnyDisplay(int x, int y)
    {
        const int slack = 64;
        try
        {
            var areas = DisplayArea.FindAll();
            if (areas is null || areas.Count == 0)
            {
                // Can't validate — allow restore rather than discarding position.
                return true;
            }

            foreach (var area in areas)
            {
                var w = area.WorkArea;
                if (x >= w.X - slack
                    && y >= w.Y - slack
                    && x < w.X + w.Width + slack
                    && y < w.Y + w.Height + slack)
                {
                    return true;
                }
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"DisplayArea probe failed: {ex.Message}");
            return true;
        }

        return false;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _debounce.Stop();
        _window.AppWindow.Changed -= OnAppWindowChanged;
        _window.Closed -= OnClosed;
        _window.Activated -= OnActivatedOnce;
        PersistFromCache();
        _disposed = true;
    }
}
