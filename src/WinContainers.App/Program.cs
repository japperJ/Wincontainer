using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Velopack;

namespace WinContainers_App;

public static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        // Velopack runs this executable during install/update/uninstall hooks and
        // expects it to exit immediately. Handle those hooks before WinUI starts so a
        // machine that cannot initialize XAML still finishes installation cleanly.
        if (TryRunVelopackHook(args))
        {
            return 0;
        }

        WinRT.ComWrappersSupport.InitializeComWrappers();
        Application.Start(p =>
        {
            var context = new DispatcherQueueSynchronizationContext(DispatcherQueue.GetForCurrentThread());
            SynchronizationContext.SetSynchronizationContext(context);
            _ = new App();
        });

        return 0;
    }

    private static bool TryRunVelopackHook(string[] args)
    {
        var isHook = args.Any(arg =>
            arg.StartsWith("--veloapp-", StringComparison.OrdinalIgnoreCase));

        if (!isHook)
        {
            VelopackApp.Build().Run();
            return false;
        }

        // The app registers no Velopack hooks, so there is nothing to do here. A
        // failure must not turn a completed install into "Install Partially
        // Succeeded"; Velopack has already installed the application at this point.
        try
        {
            VelopackApp.Build().Run();
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[Program] Velopack hook failed: {ex}");
        }

        return true;
    }
}
