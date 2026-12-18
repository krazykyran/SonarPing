using System.Diagnostics;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using SonarPing.Models;
using Windows.Graphics;

namespace SonarPing.Services;

/// <summary>
/// Restores and persists main-window size, position, and maximized state into <see cref="AppSettings"/>.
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

    public WindowPlacementTracker(Window window, SettingsService settings)
    {
        _window = window;
        _settings = settings;
        _debounce = window.DispatcherQueue.CreateTimer();
        _debounce.Interval = TimeSpan.FromMilliseconds(400);
        _debounce.IsRepeating = false;
        _debounce.Tick += (_, _) => PersistNow();

        _window.AppWindow.Changed += OnAppWindowChanged;
        _window.Closed += OnClosed;
    }

    public void Restore()
    {
        _suspendTracking = true;
        try
        {
            var s = _settings.Current;
            var width = s.WindowWidth > 0 ? s.WindowWidth : DefaultWidth;
            var height = s.WindowHeight > 0 ? s.WindowHeight : DefaultHeight;
            width = Math.Clamp(width, MinWidth, 10000);
            height = Math.Clamp(height, MinHeight, 10000);

            var hasPosition = s.WindowX is not null && s.WindowY is not null;
            var x = s.WindowX ?? 0;
            var y = s.WindowY ?? 0;

            if (hasPosition && !IsRectOnAnyDisplay(x, y, width, height))
            {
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

            if (s.WindowMaximized
                && _window.AppWindow.Presenter is OverlappedPresenter presenter)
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

        if (!args.DidSizeChange && !args.DidPositionChange && !args.DidPresenterChange)
        {
            return;
        }

        // Ignore minimized / hidden sizes so tray hide doesn't clobber restore bounds.
        if (sender.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Minimized }
            || !sender.IsVisible)
        {
            return;
        }

        _debounce.Stop();
        _debounce.Start();
    }

    private void OnClosed(object sender, WindowEventArgs args)
    {
        PersistNow();
    }

    private void PersistNow()
    {
        if (_disposed || _suspendTracking)
        {
            return;
        }

        try
        {
            var appWindow = _window.AppWindow;
            if (!appWindow.IsVisible)
            {
                return;
            }

            var s = _settings.Current;
            if (appWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Maximized })
            {
                s.WindowMaximized = true;
                // Keep last normal-size restore bounds already stored.
            }
            else if (appWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Minimized })
            {
                return;
            }
            else
            {
                var pos = appWindow.Position;
                var size = appWindow.Size;
                if (size.Width >= MinWidth && size.Height >= MinHeight)
                {
                    s.WindowX = pos.X;
                    s.WindowY = pos.Y;
                    s.WindowWidth = size.Width;
                    s.WindowHeight = size.Height;
                }

                s.WindowMaximized = false;
            }

            _settings.Save(s);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Window persist failed: {ex.Message}");
        }
    }

    private static bool IsRectOnAnyDisplay(int x, int y, int width, int height)
    {
        try
        {
            foreach (var area in DisplayArea.FindAll())
            {
                var w = area.WorkArea;
                // Require the top-left of the window to land in a work area (simple, robust).
                if (x >= w.X && y >= w.Y && x < w.X + w.Width && y < w.Y + w.Height)
                {
                    return true;
                }
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"DisplayArea probe failed: {ex.Message}");
        }

        return false;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _debounce.Stop();
        _window.AppWindow.Changed -= OnAppWindowChanged;
        _window.Closed -= OnClosed;
        PersistNow();
    }
}
