using System.Diagnostics;

namespace SonarPing.Services;

/// <summary>
/// Ensures only one SonarPing process runs. A second launch signals the first to
/// foreground (including when it is hidden in the tray) and then exits.
/// </summary>
public sealed class SingleInstanceGuard : IDisposable
{
    private const string MutexName = @"Local\SonarPing.SingleInstance.v1";
    private const string EventName = @"Local\SonarPing.Activate.v1";

    private readonly Mutex _mutex;
    private readonly EventWaitHandle _activateEvent;
    private RegisteredWaitHandle? _wait;
    private Action? _onActivate;
    private bool _disposed;

    private SingleInstanceGuard(Mutex mutex, EventWaitHandle activateEvent)
    {
        _mutex = mutex;
        _activateEvent = activateEvent;
    }

    /// <summary>
    /// Acquires the single-instance mutex. If another instance owns it, signals that
    /// instance to activate and returns <c>false</c>.
    /// </summary>
    public static bool TryAcquire(out SingleInstanceGuard? guard)
    {
        guard = null;
        Mutex? mutex = null;
        EventWaitHandle? activateEvent = null;

        try
        {
            mutex = new Mutex(initiallyOwned: true, MutexName, out var createdNew);
            activateEvent = new EventWaitHandle(false, EventResetMode.AutoReset, EventName);

            if (!createdNew)
            {
                // Wake the existing instance, then bail out of this process.
                activateEvent.Set();
                activateEvent.Dispose();
                mutex.Dispose();
                return false;
            }

            guard = new SingleInstanceGuard(mutex, activateEvent);
            mutex = null;
            activateEvent = null;
            return true;
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Single-instance acquire failed: {ex.Message}");
            // Fail open — allow this launch rather than blocking the app entirely.
            activateEvent?.Dispose();
            try
            {
                mutex?.ReleaseMutex();
            }
            catch
            {
                // Ignore.
            }

            mutex?.Dispose();
            guard = null;
            return true;
        }
    }

    /// <summary>Starts listening for activation requests from later launches.</summary>
    public void Listen(Action onActivate)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _onActivate = onActivate ?? throw new ArgumentNullException(nameof(onActivate));

        _wait?.Unregister(null);
        _wait = ThreadPool.RegisterWaitForSingleObject(
            _activateEvent,
            OnActivateSignaled,
            null,
            Timeout.Infinite,
            executeOnlyOnce: false);
    }

    private void OnActivateSignaled(object? state, bool timedOut)
    {
        var handler = _onActivate;
        if (handler is null)
        {
            return;
        }

        try
        {
            handler();
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Single-instance activate handler failed: {ex.Message}");
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _onActivate = null;

        try
        {
            _wait?.Unregister(null);
        }
        catch
        {
            // Ignore unregister races on shutdown.
        }

        _wait = null;

        try
        {
            _activateEvent.Dispose();
        }
        catch
        {
            // Ignore.
        }

        try
        {
            _mutex.ReleaseMutex();
        }
        catch
        {
            // Mutex may already be abandoned/released.
        }

        try
        {
            _mutex.Dispose();
        }
        catch
        {
            // Ignore.
        }
    }
}
