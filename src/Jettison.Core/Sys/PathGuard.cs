namespace Jettison.Core.Sys;

/// <summary>
/// The last check before anything is removed, independent of the rules and scanners: even a wrong rule
/// cannot remove Windows, a whole profile, or the user's documents.
/// </summary>
public sealed class PathGuard
{
    private readonly List<string> _fixedFolders = [];      // these folders themselves, and everything they lie in
    private readonly List<string> _noGo = [];              // these and everything below
    private readonly List<string> _windowsAllowed = [];    // the only places inside Windows
    private readonly List<string> _excluded = [];
    private readonly List<string> _desktops = [];
    private readonly string _windows;
    private readonly List<string> _programs = [];          // programs and their data: never moved from the list of large files
    private readonly List<string> _own = [];
    private readonly string _users;

    public PathGuard(CleanContext context)
    {
        _windows = Real(context.Windows);
        foreach (string name in (string[])["WINDIR", "PROGRAMFILES", "PROGRAMFILES(X86)", "PROGRAMDATA", "USERPROFILE", "LOCALAPPDATA",
                     "APPDATA", "LOCALLOW", "TEMP", "STARTMENU", "COMMONSTARTMENU"])
            if (context[name].Length > 0) _fixedFolders.Add(Real(context[name]));
        _fixedFolders.Add(Path.Combine(Real(context["LOCALAPPDATA"]), "Microsoft"));
        _fixedFolders.Add(Path.Combine(Real(context["APPDATA"]), "Microsoft"));
        _fixedFolders.Add(Path.Combine(Real(context["PROGRAMDATA"]), "Microsoft"));

        foreach (string name in (string[])["PROGRAMFILES", "PROGRAMFILES(X86)", "PROGRAMDATA", "LOCALAPPDATA", "APPDATA", "LOCALLOW"])
            if (context[name].Length > 0) _programs.Add(Real(context[name]));
        _users = Path.GetDirectoryName(Real(context["USERPROFILE"])) ?? "";
        _own.AddRange(context.OwnFolders.Select(Real));

        _noGo.AddRange(context.PersonalFolders.Select(Real));
        _noGo.AddRange(context.OwnFolders.Select(Real));
        _desktops.AddRange(new[] { context["DESKTOP"], context["COMMONDESKTOP"] }.Where(d => d.Length > 0).Select(Real));

        foreach (string allowed in (string[])["Temp", "Logs", "Panther", "Minidump", "MEMORY.DMP", "LiveKernelReports",
                     @"SoftwareDistribution\Download", @"System32\LogFiles\HTTPERR",
                     @"ServiceProfiles\NetworkService\AppData\Local\Microsoft\Windows\DeliveryOptimization\Cache"])
            _windowsAllowed.Add(Path.Combine(_windows, allowed));

        _excluded.AddRange(context.Settings.Exclusions.Where(e => e.Length > 3).Select(Real));
    }

    private static string Real(string path)
    {
        if (path.Length == 0) return "";
        path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        return FileSystem.Resolve(path) ?? path;
    }

    public static bool IsInside(string path, string folder) =>
        folder.Length > 0 && path.Length > folder.Length && path.StartsWith(folder, StringComparison.OrdinalIgnoreCase)
        && (folder[^1] == '\\' || path[folder.Length] == '\\');

    public static bool IsInsideOrSame(string path, string folder) =>
        path.Equals(folder, StringComparison.OrdinalIgnoreCase) || IsInside(path, folder);

    public bool IsExcluded(string path) => _excluded.Any(e => IsInsideOrSame(path, e));

    /// <summary>
    /// Null if a file that the user picked may go to the Recycle Bin, otherwise the reason why not. Unlike <see cref="Refuse"/>
    /// this allows personal files, and nothing that belongs to Windows or a program.
    /// </summary>
    public string? RefuseMove(string path)
    {
        if (path.Length < 4 || path[1] != ':' || path[2] != '\\') return "not a local path";
        if (!string.Equals(Path.GetFullPath(path), path, StringComparison.OrdinalIgnoreCase)) return "not a full path";
        if (IsExcluded(path)) return "on your list of exclusions";
        if (IsInsideOrSame(path, _windows)) return "part of Windows";
        if (_own.Any(o => IsInsideOrSame(path, o))) return "part of Jettison";
        if (_programs.Any(p => IsInsideOrSame(path, p))) return "belongs to a program";

        string[] parts = path[3..].Split('\\');
        if (parts[0].Equals("$Recycle.Bin", StringComparison.OrdinalIgnoreCase)) return "in the Recycle Bin";
        if (parts[0].StartsWith('$') || parts[0].ToUpperInvariant() is "SYSTEM VOLUME INFORMATION" or "RECOVERY" or "BOOT" or "EFI" or "WINDOWS.OLD"
            or "PAGEFILE.SYS" or "SWAPFILE.SYS" or "HIBERFIL.SYS" or "DUMPSTACK.LOG.TMP") return "part of Windows";
        if (parts.Any(p => p.StartsWith('.'))) return "belongs to a program";   // .git, .nuget, .docker
        // The data of programs of other users.
        if (_users.Length > 3 && IsInside(path, _users) && path[(_users.Length + 1)..].Split('\\') is [_, var below, ..] && below.Equals("AppData", StringComparison.OrdinalIgnoreCase))
            return "belongs to a program";
        return null;
    }

    /// <summary>Null if the file or folder may be removed, otherwise the reason why not.</summary>
    public string? Refuse(string path, IReadOnlyList<string> roots)
    {
        if (path.Length < 4 || path[1] != ':' || path[2] != '\\') return "not a local path";
        if (!string.Equals(Path.GetFullPath(path), path, StringComparison.OrdinalIgnoreCase)) return "not a full path";
        if (!roots.Any(r => IsInsideOrSame(path, r))) return "outside the scanned folder";
        if (_fixedFolders.Any(f => IsInsideOrSame(f, path))) return "a system folder";
        if (IsExcluded(path)) return "on your list of exclusions";
        if (IsInsideOrSame(path, _windows) && !_windowsAllowed.Any(a => IsInsideOrSame(path, a))) return "part of Windows";
        if (_desktops.Any(d => IsInside(path, d)) && path.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase)) return null;
        if (_noGo.Any(f => IsInsideOrSame(path, f) || IsInside(f, path))) return "a personal folder";
        return null;
    }
}
