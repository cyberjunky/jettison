using System.Runtime.InteropServices;
using System.Windows;

namespace Jettison.Setup;

internal static class Program
{
    private const uint LoadLibrarySearchSystem32 = 0x800;

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetDefaultDllDirectories(uint flags);

    [STAThread]
    private static int Main(string[] args)
    {
        // Setup runs elevated from the Downloads folder: never load a DLL that lies next to it.
        SetDefaultDllDirectories(LoadLibrarySearchSystem32);
        System.Net.ServicePointManager.SecurityProtocol |= System.Net.SecurityProtocolType.Tls12;
        bool Has(string name) => args.Contains(name, StringComparer.OrdinalIgnoreCase);
        bool uninstall = Has("/uninstall");
#if DEBUG
        // --test <folder>: releases come from <folder>\release, and the folder stands in for this computer.
        int test = Array.IndexOf(args, "--test");
        if (test >= 0) Installer.TestFolder = args[test + 1];
        if (test < 0) { MessageBox.Show("Debug builds of Setup need --test <folder>."); return 1; }
#endif
        if (Has("/quiet")) return Quiet(uninstall);
        new Application().Run(new SetupWindow(uninstall));
        return 0;
    }

    /// <summary>Without a window, for winget and scripts. 0 means success; the user's settings and backups always stay.</summary>
    private static int Quiet(bool uninstall)
    {
        try
        {
            if (uninstall) { Installer.Uninstall(removeData: false); return 0; }
            var release = Task.Run(() => Installer.FindLatestAsync(CancellationToken.None)).GetAwaiter().GetResult();
            if (Installer.InstalledVersion() is { } installed && installed >= release.Version) return 0;
            byte[] package = Task.Run(() => Installer.DownloadAsync(release, _ => { }, CancellationToken.None)).GetAwaiter().GetResult();
            Installer.Install(package, release.Version);
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex.Message);
#if DEBUG
            File.WriteAllText(Path.Combine(Installer.TestFolder!, "error.txt"), ex.ToString());
#endif
            return 1;
        }
    }
}
