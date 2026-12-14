using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Jettison.Core.Sys;
using Microsoft.CSharp.RuntimeBinder;
using Microsoft.Win32;
using Windows.Management.Deployment;

namespace Jettison.Core.Scanning;

/// <summary>
/// Everything that shows that a program is still there: installed programs, Store apps, services, scheduled tasks,
/// startup entries, shortcuts, PATH and running programs. A folder is only called a leftover if none of these points to it.
/// </summary>
public sealed class InstalledPrograms
{
    private static readonly HashSet<string> Generic = new(StringComparer.OrdinalIgnoreCase)
    {
        "app", "apps", "bin", "lib", "program", "programs", "files", "common", "local", "roaming", "appdata", "system32", "windows", "users", "user", "data",
        "update", "updater", "setup", "uninstall", "unins000", "install", "installer", "launcher", "client", "server", "service", "services", "tools", "tool",
        "software", "version", "microsoft", "corporation", "inc", "ltd", "llc", "gmbh", "company", "technologies", "technology", "systems", "team", "the",
        "for", "and", "with", "package", "packages", "runtime", "desktop", "studio", "manager", "driver", "drivers", "helper", "x64", "x86", "win32", "win64",
        "google", "current", "resources", "programfiles", "programfilesx86", "programdata", "main", "core", "shell", "host", "test", "demo", "system",
    };

    private readonly HashSet<string> _names = new(StringComparer.Ordinal);
    private readonly HashSet<string> _words = new(StringComparer.Ordinal);
    private readonly SortedSet<string> _paths = new(StringComparer.OrdinalIgnoreCase);

    internal static string Normalize(string s) => new([.. s.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant)]);

    public void AddName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return;
        string n = Normalize(name);
        if (n.Length >= 2 && !Generic.Contains(n)) _names.Add(n);
        foreach (string word in Words(name)) _words.Add(word);
    }

    private static IEnumerable<string> Words(string name) =>
        name.Split([' ', '.', '-', '_', ',', '(', ')', '+'], StringSplitOptions.RemoveEmptyEntries)
            .Select(Normalize).Where(w => w.Length >= 4 && !w.All(char.IsDigit) && !Generic.Contains(w));

    public void AddPath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || path.Length < 4 || path[1] != ':') return;
        path = path.TrimEnd('\\');
        if (!_paths.Add(path)) return;
        // The folders on the way are also names of the program: C:\Program Files\Vendor\App\app.exe.
        string[] parts = path.Split('\\');
        bool inProfile = parts.Length > 3 && parts[1].Equals("Users", StringComparison.OrdinalIgnoreCase);
        foreach (string part in parts.Skip(inProfile ? 3 : 1)) AddName(Path.HasExtension(part) ? Path.GetFileNameWithoutExtension(part) : part);
    }

    /// <summary>Whether something installed lies in this folder.</summary>
    public bool UsesFolder(string folder) =>
        _paths.GetViewBetween(folder, folder + "\\\uFFFF").Any(path => PathGuard.IsInsideOrSame(path, folder));

    /// <summary>
    /// Whether a folder name looks like the name of something installed. Meant to say yes too often:
    /// a missed leftover is harmless, a wrongly reported one is not.
    /// </summary>
    public bool KnowsName(string folderName)
    {
        string n = Normalize(folderName);
        if (n.Length == 0 || _names.Contains(n)) return true;
        if (n.Length >= 4 && _names.Any(k => k.Contains(n, StringComparison.Ordinal) || (k.Length >= 5 && n.Contains(k, StringComparison.Ordinal)))) return true;
        return Words(folderName).Any(_words.Contains);
    }

    public static InstalledPrograms Collect(CleanContext context, TargetFinder targets, CancellationToken ct)
    {
        var p = new InstalledPrograms();

        foreach (var (hive, key) in RegistryPlaces.Uninstall)
            foreach (string name in RegistryPlaces.SubKeys(context, hive, key))
            {
                using var app = context.OpenKey(hive, $@"{key}\{name}");
                // An entry of which everything is gone does not prove that the program is installed.
                if (app is null || RegistryScanner.DeadUninstallEntry(app, targets) is not null) continue;
                p.AddName(RegistryPlaces.Text(app, "DisplayName"));
                p.AddName(RegistryPlaces.Text(app, "Publisher"));
                if (!name.StartsWith('{')) p.AddName(name);
                if (RegistryPlaces.Text(app, "InstallLocation") is { Length: > 0 } location) p.AddPath(context.Expand(location.Trim().Trim('"')));
                p.AddPath(targets.Existing(RegistryPlaces.Text(app, "UninstallString")));
                p.AddPath(targets.Existing(RegistryPlaces.Text(app, "DisplayIcon")));
            }

        foreach (var (hive, key) in RegistryPlaces.AppPaths)
            foreach (string name in RegistryPlaces.SubKeys(context, hive, key))
            {
                using var app = context.OpenKey(hive, $@"{key}\{name}");
                p.AddPath(targets.Existing(RegistryPlaces.Text(app, null)));
            }
        foreach (var (hive, key) in RegistryPlaces.Run)
            foreach (var (_, command) in RegistryPlaces.Values(context, hive, key)) p.AddPath(targets.Existing(command));
        ct.ThrowIfCancellationRequested();

        const string services = @"SYSTEM\CurrentControlSet\Services";
        foreach (string name in RegistryPlaces.SubKeys(context, RegistryHive.LocalMachine, services))
        {
            using var service = context.OpenKey(RegistryHive.LocalMachine, $@"{services}\{name}");
            string? file = targets.Existing(RegistryPlaces.Text(service, "ImagePath"));
            if (file is null || PathGuard.IsInside(file, context.Windows)) continue;
            p.AddPath(file);
            p.AddName(name);
        }

        foreach (var (hive, key) in RegistryPlaces.ClassIds)
            foreach (string id in RegistryPlaces.SubKeys(context, hive, key))
                foreach (string server in RegistryPlaces.ComServers)
                {
                    ct.ThrowIfCancellationRequested();
                    using var com = context.OpenKey(hive, $@"{key}\{id}\{server}");
                    string? file = com is null ? null : targets.Existing(RegistryPlaces.Text(com, null));
                    if (file is not null && !PathGuard.IsInside(file, context.Windows)) p.AddPath(file);
                }

        foreach (string menu in (string[])[context["STARTMENU"], context["COMMONSTARTMENU"], context["DESKTOP"], context["COMMONDESKTOP"]])
            foreach (var item in FileSystem.Walk(menu, ct: ct))
                if (item is FileInfo { Extension: ".lnk" } lnk)
                {
                    string name = Path.GetFileNameWithoutExtension(lnk.Name);
                    string? target = Shortcut.Target(lnk.FullName);
                    if (target is null) p.AddName(name);   // a Store app or a part of Windows
                    else if (targets.Existing($"\"{target}\"") is { } file)
                    {
                        // A shortcut to a document or folder says nothing about programs.
                        if (Path.GetExtension(file).ToLowerInvariant() is not (".exe" or ".bat" or ".cmd")) continue;
                        p.AddPath(file);
                        p.AddName(name);
                    }
                }

        if (!context.IsSandbox) p.CollectLive(context, targets, ct);
        return p;
    }

    /// <summary>What can only be asked from the real system.</summary>
    private void CollectLive(CleanContext context, TargetFinder targets, CancellationToken ct)
    {
        foreach (string folder in context["PATH"].Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            string path = context.Expand(folder.Trim().Trim('"'));
            if (path.Length < 4 || PathGuard.IsInsideOrSame(path, context.Windows)) continue;
            AddPath(path);
            foreach (var item in FileSystem.Children(path))
                if (item is FileInfo && item.Extension.ToLowerInvariant() is ".exe" or ".cmd" or ".bat") AddName(Path.GetFileNameWithoutExtension(item.Name));
        }

        foreach (var process in Process.GetProcesses())
            using (process)
            {
                ct.ThrowIfCancellationRequested();
                AddName(process.ProcessName);
                try { if (process.MainModule?.FileName is { } file && !PathGuard.IsInside(file, context.Windows)) AddPath(file); }
                catch (Exception ex) when (ex is Win32Exception or InvalidOperationException) { }   // protected, or just ended
            }

        try
        {
            foreach (var package in new PackageManager().FindPackagesForUser(""))
            {
                AddName(package.Id.Name);
                try { AddName(package.DisplayName); AddName(package.PublisherDisplayName); }
                catch (Exception) { }   // a damaged package has no readable manifest
            }
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or COMException) { }

        try { CollectTasks(targets); }
        catch (Exception ex) when (ex is COMException or RuntimeBinderException or IOException or UnauthorizedAccessException) { }
    }

    private void CollectTasks(TargetFinder targets)
    {
        dynamic scheduler = Activator.CreateInstance(Type.GetTypeFromProgID("Schedule.Service")!)!;
        scheduler.Connect();
        Visit(scheduler.GetFolder(@"\"));

        void Visit(dynamic folder)
        {
            foreach (dynamic task in folder.GetTasks(1))
                foreach (dynamic action in task.Definition.Actions)
                    if ((int)action.Type == 0) AddPath(targets.Existing((string)action.Path));   // TASK_ACTION_EXEC
            foreach (dynamic sub in folder.GetFolders(0))
                if ((string)sub.Name != "Microsoft") Visit(sub);
        }
    }
}
