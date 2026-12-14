using System.Runtime.InteropServices;

namespace Jettison.App.Native;

/// <summary>The few Win32 calls the app needs, source-generated with LibraryImport.</summary>
internal static partial class User32
{
    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool SetForegroundWindow(nint hwnd);

    [LibraryImport("user32.dll")]
    public static partial uint GetDpiForWindow(nint hwnd);
}

internal static partial class Session
{
    [LibraryImport("wtsapi32.dll", EntryPoint = "WTSQuerySessionInformationW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool WTSQuerySessionInformation(nint server, uint session, int infoClass, out nint buffer, out uint bytes);

    [LibraryImport("wtsapi32.dll")]
    private static partial void WTSFreeMemory(nint memory);

    /// <summary>The user who is signed in to this session. Differs from the user of this process after "run as" with another account.</summary>
    public static string? SignedInUser()
    {
        const uint currentSession = uint.MaxValue;
        const int userName = 5;
        if (!WTSQuerySessionInformation(0, currentSession, userName, out nint buffer, out _)) return null;
        try { return Marshal.PtrToStringUni(buffer); }
        finally { WTSFreeMemory(buffer); }
    }
}
