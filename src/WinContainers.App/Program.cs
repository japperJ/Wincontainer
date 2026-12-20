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

        InitializeWindowsAppRuntime();

        WinRT.ComWrappersSupport.InitializeComWrappers();
        Application.Start(p =>
        {
            var context = new DispatcherQueueSynchronizationContext(DispatcherQueue.GetForCurrentThread());
            SynchronizationContext.SetSynchronizationContext(context);
            _ = new App();
        });

        return 0;
    }

    private static void InitializeWindowsAppRuntime()
    {
        // Self-contained WinUI needs Microsoft.WindowsAppRuntime.dll loaded before
        // XAML activation. The SDK normally does this in a module initializer, which
        // runs before Main and would defeat the hook early return above. This mirrors
        // the SDK's UndockedRegFreeWinRT auto-initializer on the UI path instead.
        Environment.SetEnvironmentVariable("MICROSOFT_WINDOWSAPPRUNTIME_BASE_DIRECTORY", AppContext.BaseDirectory);
        _ = WindowsAppRuntime_EnsureIsLoaded();
    }

    [System.Runtime.InteropServices.DllImport(
        "Microsoft.WindowsAppRuntime.dll",
        CharSet = System.Runtime.InteropServices.CharSet.Unicode,
        ExactSpelling = true)]
    private static extern int WindowsAppRuntime_EnsureIsLoaded();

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
