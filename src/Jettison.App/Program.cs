using System.ComponentModel;
using System.Diagnostics;
using Jettison.App.Services;
using Jettison.Core.Sys;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.Windows.AppLifecycle;

namespace Jettison.App;

public static class Program
{
    /// <summary>Debug builds only (--demo &lt;folder&gt;): a made-up PC, for screenshots and for trying things out.</summary>
    public static string? DemoDirectory { get; private set; }

    /// <summary>Debug builds only (--page &lt;name&gt;): open on this page.</summary>
    public static string? StartPage { get; private set; }

    /// <summary>Debug builds only (--donate): show the donation card right away.</summary>
    public static bool AskDonation { get; private set; }

    [STAThread]
    private static int Main(string[] args)
    {
        WinRT.ComWrappersSupport.InitializeComWrappers();

        // A normal and an administrator instance are different keys: Windows does not let them talk to each other,
        // and "Restart as administrator" starts the new one while the old one is still closing.
        string key = CleanContext.ProcessIsElevated ? "Jettison.Administrator" : "Jettison.User";
#if DEBUG
        DemoDirectory = Argument(args, "--demo");
        StartPage = Argument(args, "--page");
        AskDonation = args.Contains("--donate");
        if (DemoDirectory is not null)
        {
            key = $"Jettison.Demo.{Environment.ProcessId}";
            DemoMode.Prepare(DemoDirectory);
        }
#endif
        var instance = AppInstance.FindOrRegisterForKey(key);
        if (!instance.IsCurrent)
        {
            // Bring the running instance to the front instead of starting a second one.
            var activation = AppInstance.GetCurrent().GetActivatedEventArgs();
            Task.Run(() => instance.RedirectActivationToAsync(activation).AsTask()).Wait();
            return 0;
        }

        Application.Start(p =>
        {
            // Exceptions from async event handlers are reported instead of ending the process.
            SynchronizationContext.SetSynchronizationContext(new SafeSynchronizationContext(DispatcherQueue.GetForCurrentThread()));
            _ = new App();
        });
#if DEBUG
        if (DemoDirectory is not null) DemoMode.RemoveRegistry();
#endif
        return 0;
    }

#if DEBUG
    private static string? Argument(string[] args, string name)
    {
        int i = Array.FindIndex(args, a => a.Equals(name, StringComparison.OrdinalIgnoreCase));
        return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
    }
#endif

    /// <summary>Starts this exe again through UAC. Returns false if the user declined.</summary>
    public static bool RelaunchElevated()
    {
        try
        {
            Process.Start(new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = true, Verb = "runas" });
            return true;
        }
        catch (Win32Exception) { return false; }   // ERROR_CANCELLED
    }
}
