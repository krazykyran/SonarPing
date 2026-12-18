using System.Threading;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using SonarPing.Services;

namespace SonarPing;

public static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        WinRT.ComWrappersSupport.InitializeComWrappers();

        if (!SingleInstanceGuard.TryAcquire(out var guard) || guard is null)
        {
            // Another SonarPing is already running (possibly in the tray).
            return;
        }

        try
        {
            Application.Start(p =>
            {
                var context = new DispatcherQueueSynchronizationContext(
                    DispatcherQueue.GetForCurrentThread());
                SynchronizationContext.SetSynchronizationContext(context);
                _ = new App(guard);
            });
        }
        finally
        {
            guard.Dispose();
        }
    }
}
