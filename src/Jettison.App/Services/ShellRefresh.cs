using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Jettison.App.Services;

/// <summary>Tells Windows that settings changed in the registry, and restarts File Explorer when the user asks for it.</summary>
internal static partial class ShellRefresh
{
    private const uint SettingChange = 0x001A, AbortIfHung = 0x0002;
    private const nint Broadcast = 0xFFFF;

    [LibraryImport("user32.dll", EntryPoint = "SendMessageTimeoutW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint SendMessageTimeout(nint window, uint message, nint wParam, string lParam, uint flags, uint timeout, out nint result);

    [LibraryImport("shell32.dll")]
    private static partial void SHChangeNotify(int eventId, uint flags, nint item1, nint item2);

    [LibraryImport("user32.dll")]
    private static partial nint GetShellWindow();

    [LibraryImport("user32.dll")]
    private static partial uint GetWindowThreadProcessId(nint window, out uint processId);

    /// <summary>Many settings of the taskbar and File Explorer are read again after this. Can take a moment: not for the UI thread.</summary>
    public static void Notify()
    {
        foreach (string area in (string[])["TraySettings", "Policy"])
            SendMessageTimeout(Broadcast, SettingChange, 0, area, AbortIfHung, 200, out _);
        SHChangeNotify(0x08000000, 0, 0, 0);   // SHCNE_ASSOCCHANGED: folder windows refresh
    }

    /// <summary>Ends the File Explorer that shows the taskbar. Windows starts it again by itself; if not, this does. False if there is still no taskbar.</summary>
    public static async Task<bool> RestartExplorerAsync()
    {
        nint shell = GetShellWindow();
        if (shell != 0)
        {
            GetWindowThreadProcessId(shell, out uint id);
            using var explorer = Process.GetProcessById((int)id);
            if (!explorer.ProcessName.Equals("explorer", StringComparison.OrdinalIgnoreCase)) return false;   // another shell
            explorer.Kill();
            await explorer.WaitForExitAsync();
        }
        if (await WaitForShellAsync()) return true;
        Process.Start(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"))?.Dispose();
        return await WaitForShellAsync();
    }

    private static async Task<bool> WaitForShellAsync()
    {
        for (int i = 0; i < 50; i++)
        {
            await Task.Delay(100);
            if (GetShellWindow() != 0) return true;
        }
        return false;
    }
}
