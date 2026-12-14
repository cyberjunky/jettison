using Jettison.Core.Model;
using Jettison.Core.Sys;

namespace Jettison.Core.Scanning;

/// <summary>
/// Finds folders of programs that are no longer installed. There is no proof for that, only the absence of any sign
/// of use, so these findings always need a look and are never selected for the user. The idea of weighing several
/// signs comes from Bulk Crap Uninstaller.
/// </summary>
public sealed class LeftoverScanner(CleanContext context, PathGuard guard)
{
    private const string Programs = "Left by removed programs", Shortcuts = "Shortcuts";

    public static Category ProgramFolders { get; } = new("leftovers.programs", CleanArea.Leftovers, Programs, "Program folders",
        "Folders in Program Files that do not belong to an installed program.", Safety.Careful) { Glyph = "" };
    public static Category DataFolders { get; } = new("leftovers.data", CleanArea.Leftovers, Programs, "App data folders",
        "Data of apps that seem to be removed, or that you use without installing them. Look first: there can be saved games or wallets in it.", Safety.Careful) { Glyph = "" };
    public static Category EmptyFolders { get; } = new("leftovers.empty", CleanArea.Leftovers, Programs, "Empty folders",
        "App folders without a single file in them.", Safety.Review) { Glyph = "" };
    public static Category BrokenShortcuts { get; } = new("leftovers.shortcuts", CleanArea.Leftovers, Shortcuts, "Broken shortcuts",
        "Shortcuts in Start and on the desktop to programs and files that no longer exist.", Safety.Safe) { OnByDefault = true, Glyph = "" };

    public static IReadOnlyList<Category> Categories { get; } = [ProgramFolders, DataFolders, EmptyFolders, BrokenShortcuts];

    /// <summary>Changed more recently than this means that something still uses the folder.</summary>
    private const int RecentDays = 30;

    /// <summary>Folders that belong to Windows, drivers or shared components and have no entry of their own.</summary>
    private static readonly HashSet<string> Known = new(StringComparer.OrdinalIgnoreCase)
    {
        "Common Files", "Internet Explorer", "ModifiableWindowsApps", "MSBuild", "Reference Assemblies", "Uninstall Information", "WindowsApps", "Hyper-V",
        "dotnet", "PackageManagement", "Application Data", "Desktop", "Documents", "Start Menu", "Templates", "Favorites", "Package Cache", "Packages",
        "regid.1991-06.com.microsoft", "SoftwareDistribution", "ssh", "USOPrivate", "USOShared", "Comms", "ConnectedDevicesPlatform", "CrashDumps", "D3DSCache",
        "Diagnostics", "ElevatedDiagnostics", "History", "IconCache", "PeerDistRepub", "PlaceholderTileLogoFolder", "Programs", "Publishers", "Temp",
        "Temporary Internet Files", "VirtualStore", "Deployment", "Apps", "assembly", "IsolatedStorage", "Identities", "Media Center Programs",
        "SystemCertificates", "Credentials", "Crypto", "Protect", "Vault", "Sentry", "cache", "Intel", "NVIDIA", "NVIDIA Corporation", "AMD", "ATI", "Realtek",
        "Qualcomm", "DirectX", "Vulkan", "Khronos", "Java", "Oracle", "Python", "fonts", "Backup", "SquirrelTemp", "ASP.NET", "Whesvc",
        "Dell", "HP", "Hewlett-Packard", "Lenovo", "ASUS", "Acer", "MSI", "Jettison",
    };

    private static bool IsKnown(string name) =>
        Known.Contains(name) || name.StartsWith("Microsoft", StringComparison.OrdinalIgnoreCase) || name.StartsWith("Windows", StringComparison.OrdinalIgnoreCase)
        || name.StartsWith("Mozilla", StringComparison.OrdinalIgnoreCase) || name.StartsWith('{') || name.StartsWith('.') || Guid.TryParse(name, out _);

    public Dictionary<string, List<Finding>> Scan(InstalledPrograms installed, TargetFinder targets, CancellationToken ct)
    {
        var found = Categories.ToDictionary(c => c.Id, _ => new List<Finding>());
        (string Variable, string Below, bool ForPrograms, bool Admin)[] places =
        [
            ("PROGRAMFILES", "", true, true), ("PROGRAMFILES(X86)", "", true, true), ("LOCALAPPDATA", "Programs", true, false),
            ("LOCALAPPDATA", "", false, false), ("APPDATA", "", false, false), ("LOCALLOW", "", false, false), ("PROGRAMDATA", "", false, true),
        ];
        foreach (var (variable, below, forPrograms, admin) in places)
        {
            if (context[variable].Length == 0 || FileSystem.Resolve(Path.Combine(context[variable], below)) is not { } place) continue;
            foreach (var folder in FileSystem.Folders(place))
            {
                ct.ThrowIfCancellationRequested();
                if (IsKnown(folder.Name) || (folder.Attributes & FileAttributes.System) != 0) continue;
                if (guard.Refuse(folder.FullName, [folder.FullName]) is not null) continue;
                if (installed.UsesFolder(folder.FullName) || installed.KnowsName(folder.Name)) continue;
                if (Examine(folder, forPrograms, admin, ct) is { } finding) found[finding.CategoryId].Add(finding);
            }
        }
        found[BrokenShortcuts.Id].AddRange(ScanShortcuts(targets, ct));
        return found;
    }

    private FileFinding? Examine(DirectoryInfo folder, bool forPrograms, bool admin, CancellationToken ct)
    {
        if (!CanList(folder.FullName)) return null;
        var files = new List<FileEntry>();
        var folders = new List<string> { folder.FullName };
        var newest = DateTime.MinValue;
        int programs = 0;
        bool links = false;
        string[] roots = [folder.FullName];

        foreach (var item in FileSystem.Walk(folder.FullName, ct: ct))
        {
            if (FileSystem.IsLink(item)) { links = true; continue; }
            if (guard.Refuse(item.FullName, roots) is not null) return null;   // something excluded or protected lies inside
            if (item is DirectoryInfo)
            {
                // Without access to every part we cannot say that the folder is empty or unused.
                if (!CanList(item.FullName)) return null;
                folders.Add(item.FullName);
                continue;
            }
            var file = (FileInfo)item;
            try { files.Add(FileSystem.Entry(file)); }
            catch (IOException) { return null; }   // it is being changed right now
            if (file.LastWriteTimeUtc > newest) newest = file.LastWriteTimeUtc;
            if (file.CreationTimeUtc > newest) newest = file.CreationTimeUtc;
            if (file.Extension.ToLowerInvariant() is ".exe" or ".dll" or ".sys") programs++;
        }

        if (files.Count == 0)
        {
            if (links || folder.CreationTimeUtc > DateTime.UtcNow.AddDays(-RecentDays)) return null;
            return Make(EmptyFolders, "No files in it, and no installed program with this name.");
        }
        if (newest > DateTime.UtcNow.AddDays(-RecentDays)) return null;

        string reason = $"No installed program with this name. Last changed {newest.ToLocalTime():d}. " + (forPrograms, programs) switch
        {
            (_, 0) => "Contains no programs.",
            (true, _) => $"Contains {Format.Count(programs, "program file")}: check that it is not a program you use without installing it.",
            _ => $"Contains {Format.Count(programs, "program file")}.",
        };
        if (links) reason += " Links in it are kept.";
        return Make(forPrograms ? ProgramFolders : DataFolders, reason);

        FileFinding Make(Category category, string why) => new()
        {
            CategoryId = category.Id, Title = folder.Name, Location = folder.FullName, Reason = why, Roots = roots, Files = files,
            Directories = [.. folders.OrderByDescending(f => f.Length)], NeedsAdmin = admin,
        };
    }

    private static bool CanList(string folder)
    {
        try
        {
            using var e = Directory.EnumerateFileSystemEntries(folder).GetEnumerator();
            e.MoveNext();
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    private IEnumerable<Finding> ScanShortcuts(TargetFinder targets, CancellationToken ct)
    {
        foreach (string variable in (string[])["STARTMENU", "COMMONSTARTMENU", "DESKTOP", "COMMONDESKTOP"])
        {
            if (context[variable].Length == 0 || FileSystem.Resolve(context[variable]) is not { } root) continue;
            var items = variable.EndsWith("DESKTOP", StringComparison.Ordinal) ? FileSystem.Children(root) : FileSystem.Walk(root, ct: ct);
            foreach (var item in items)
            {
                if (item is not FileInfo file || !file.Extension.Equals(".lnk", StringComparison.OrdinalIgnoreCase) || FileSystem.IsLink(file)) continue;
                if (targets.MissingPath(Shortcut.Target(file.FullName)) is not { } missing || guard.Refuse(file.FullName, [root]) is not null) continue;
                yield return new FileFinding
                {
                    CategoryId = BrokenShortcuts.Id, Title = Path.GetFileNameWithoutExtension(file.Name), Location = file.FullName,
                    Reason = $"Points to {missing}, which does not exist.", Roots = [root], Files = [FileSystem.Entry(file)],
                    NeedsAdmin = variable.StartsWith("COMMON", StringComparison.Ordinal),
                };
            }
        }
    }
}
