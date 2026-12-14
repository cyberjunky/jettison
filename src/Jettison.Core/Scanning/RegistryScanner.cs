using Jettison.Core.Model;
using Jettison.Core.Sys;
using Microsoft.Win32;

namespace Jettison.Core.Scanning;

/// <summary>The registry keys that the scanners read.</summary>
internal static class RegistryPlaces
{
    private const string Cv = @"Software\Microsoft\Windows\CurrentVersion", Cv32 = @"Software\WOW6432Node\Microsoft\Windows\CurrentVersion";
    private const RegistryHive User = RegistryHive.CurrentUser, Machine = RegistryHive.LocalMachine;

    public static readonly (RegistryHive Hive, string Key)[]
        Uninstall = [(User, Cv + @"\Uninstall"), (Machine, Cv + @"\Uninstall"), (Machine, Cv32 + @"\Uninstall")],
        AppPaths = [(User, Cv + @"\App Paths"), (Machine, Cv + @"\App Paths"), (Machine, Cv32 + @"\App Paths")],
        Run = [(User, Cv + @"\Run"), (User, Cv + @"\RunOnce"), (Machine, Cv + @"\Run"), (Machine, Cv + @"\RunOnce"), (Machine, Cv32 + @"\Run"), (Machine, Cv32 + @"\RunOnce")],
        ClassIds = [(User, @"Software\Classes\CLSID"), (User, @"Software\Classes\WOW6432Node\CLSID"), (Machine, @"Software\Classes\CLSID"), (Machine, @"Software\Classes\WOW6432Node\CLSID")],
        SharedDlls = [(Machine, Cv + @"\SharedDLLs"), (Machine, Cv32 + @"\SharedDLLs")],
        InstallerFolders = [(Machine, Cv + @"\Installer\Folders")],
        MuiCache = [(User, @"Software\Classes\Local Settings\Software\Microsoft\Windows\Shell\MuiCache")],
        Compatibility =
        [
            (User, @"Software\Microsoft\Windows NT\CurrentVersion\AppCompatFlags\Layers"),
            (User, @"Software\Microsoft\Windows NT\CurrentVersion\AppCompatFlags\Compatibility Assistant\Store"),
            (Machine, @"Software\Microsoft\Windows NT\CurrentVersion\AppCompatFlags\Layers"),
        ],
        OpenWith = [(User, @"Software\Classes\Applications"), (Machine, @"Software\Classes\Applications")],
        Menus =
        [
            .. new[] { User, Machine }.SelectMany(h => new[] { "*", "Directory", @"Directory\Background", "Drive", "Folder", "AllFilesystemObjects" }
                .Select(type => (h, $@"Software\Classes\{type}\shell"))),
        ],
        Firewall = [(Machine, @"SYSTEM\CurrentControlSet\Services\SharedAccess\Parameters\FirewallPolicy\FirewallRules")];

    public static readonly string[] ComServers = ["InprocServer32", "LocalServer32"];

    public static string[] SubKeys(CleanContext context, RegistryHive hive, string key)
    {
        using var k = context.OpenKey(hive, key);
        try { return k?.GetSubKeyNames() ?? []; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return []; }
    }

    /// <summary>All text values with their raw data: environment variables are not filled in.</summary>
    public static List<(string Name, string Text)> Values(CleanContext context, RegistryHive hive, string key)
    {
        using var k = context.OpenKey(hive, key);
        var values = new List<(string, string)>();
        if (k is null) return values;
        foreach (string name in k.GetValueNames())
            values.Add((name, k.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string ?? ""));
        return values;
    }

    public static string? Text(RegistryKey? key, string? value)
    {
        try { return key?.GetValue(value, null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }
}

/// <summary>Finds registry entries that refer to files or folders that no longer exist.</summary>
public sealed class RegistryScanner(CleanContext context, TargetFinder targets)
{
    private TargetFinder Targets => targets;

    private const string Programs = "Programs", Shell = "File Explorer and Start", System = "System components";

    private static Category Cat(string id, string group, string name, string description, string glyph, Safety safety = Safety.Safe) =>
        new("registry." + id, CleanArea.Registry, group, name, description, safety) { OnByDefault = safety == Safety.Safe, Glyph = glyph };

    private sealed record Check(Category Category, Func<RegistryScanner, IEnumerable<Finding>> Scan);

    private static readonly Check[] Checks =
    [
        new(Cat("uninstall", Programs, "Uninstall entries", "Programs in the list of installed apps whose folder and uninstaller are gone.", "\uE71D"), s => s.Uninstall()),
        new(Cat("run", Programs, "Startup entries", "Programs that should start when you sign in, but no longer exist.", "\uE7E8"), s => s.Values(RegistryPlaces.Run, "run", v => s.Targets.Missing(v.Text))),
        new(Cat("apppaths", Programs, "Program locations", "Names for the Run dialog (App Paths) of programs that no longer exist.", "\uE8B7"), s => s.AppPaths()),
        new(Cat("compat", Programs, "Compatibility settings", "Compatibility settings stored for programs that no longer exist.", "\uE90F"), s => s.Values(RegistryPlaces.Compatibility, "compat", v => s.Targets.MissingPath(v.Name))),
        new(Cat("muicache", Shell, "Remembered program names", "Names that File Explorer remembers (MuiCache) of programs that no longer exist.", "\uE8FD"), s => s.Values(RegistryPlaces.MuiCache, "muicache", s.MuiCache)),
        new(Cat("menus", Shell, "Context menu commands", "Commands in the right-click menu that start a program that no longer exists.", "\uE712"), s => s.Commands(RegistryPlaces.Menus, "menus")),
        new(Cat("openwith", Shell, "Open with", "Programs in the \u201cOpen with\u201d list that no longer exist.", "\uE7AC"), s => s.OpenWith()),
        new(Cat("shareddlls", System, "Shared files", "The use counter of shared program files that no longer exist.", "\uE943", Safety.Review), s => s.Values(RegistryPlaces.SharedDlls, "shareddlls", v => s.Targets.MissingPath(v.Name))),
        new(Cat("installer", System, "Installer folders", "Folders that Windows Installer remembers, but that no longer exist.", "\uE838", Safety.Review), s => s.Values(RegistryPlaces.InstallerFolders, "installer", s.InstallerFolder)),
        new(Cat("firewall", System, "Firewall rules", "Windows Firewall rules for programs that no longer exist.", "\uE83D", Safety.Review), s => s.Values(RegistryPlaces.Firewall, "firewall", s.Firewall)),
        new(Cat("com", System, "COM components", "Components (COM and ActiveX) whose program file no longer exists.", "\uE950", Safety.Careful), s => s.ComClasses()),
    ];

    public static IReadOnlyList<Category> Categories { get; } = [.. Checks.Select(c => c.Category)];

    public List<Finding> Scan(string categoryId, CancellationToken ct)
    {
        var found = new List<Finding>();
        foreach (var finding in Checks.First(c => c.Category.Id == categoryId).Scan(this))
        {
            ct.ThrowIfCancellationRequested();
            found.Add(finding);
        }
        return found;
    }

    private static RegistryFinding Make(string category, RegistryHive hive, string key, string? value, string missing, string? title) => new()
    {
        CategoryId = "registry." + category,
        Title = string.IsNullOrWhiteSpace(title) ? Path.GetFileName(missing.TrimEnd('\\')) : title,
        Location = CleanContext.KeyName(hive, key) + (value is null ? "" : $" › {(value.Length == 0 ? "(Default)" : value)}"),
        Reason = $"{missing} does not exist.",
        Hive = hive, SubKey = key, ValueName = value, MissingPath = missing,
        NeedsAdmin = hive == RegistryHive.LocalMachine,
    };

    private IEnumerable<Finding> Values((RegistryHive, string)[] places, string category, Func<(string Name, string Text), string?> missingPath)
    {
        foreach (var (hive, key) in places)
            foreach (var value in RegistryPlaces.Values(context, hive, key))
                if (value.Name.Length > 0 && missingPath(value) is { } missing)
                    yield return Make(category, hive, key, value.Name, missing, category == "run" ? value.Name : null);
    }

    private string? MuiCache((string Name, string Text) value)
    {
        foreach (string suffix in (string[])[".FriendlyAppName", ".ApplicationCompany"])
            if (value.Name.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)) return targets.MissingPath(value.Name[..^suffix.Length]);
        return null;
    }

    /// <summary>An installed program can have folders that it only makes when needed: the folder above must be gone too.</summary>
    private string? InstallerFolder((string Name, string Text) value) =>
        targets.MissingPath(Path.GetDirectoryName(value.Name.TrimEnd('\\'))) is null ? null : targets.MissingPath(value.Name);

    private string? Firewall((string Name, string Text) value)
    {
        // v2.31|Action=Allow|Active=TRUE|Dir=In|Protocol=6|App=C:\Program Files\App\app.exe|Name=App|
        string? app = value.Text.Split('|').FirstOrDefault(p => p.StartsWith("App=", StringComparison.OrdinalIgnoreCase));
        return app is null ? null : targets.MissingPath(app[4..]);
    }

    /// <summary>
    /// The uninstaller that is missing, if also the folder and the icon of the program are missing. Entries of Windows
    /// Installer are left alone: they can be repaired and removed without the files.
    /// </summary>
    internal static string? DeadUninstallEntry(RegistryKey app, TargetFinder targets)
    {
        if (app.GetValue("WindowsInstaller") is 1 || app.GetValue("SystemComponent") is 1) return null;
        if (targets.Missing(RegistryPlaces.Text(app, "UninstallString")) is not { } uninstaller) return null;
        if (RegistryPlaces.Text(app, "InstallLocation") is { } location && !string.IsNullOrWhiteSpace(location) && targets.MissingPath(location) is null) return null;
        if (RegistryPlaces.Text(app, "DisplayIcon") is { } icon && !string.IsNullOrWhiteSpace(icon) && targets.Missing(icon) is null) return null;
        return uninstaller;
    }

    private IEnumerable<Finding> Uninstall()
    {
        foreach (var (hive, key) in RegistryPlaces.Uninstall)
            foreach (string name in RegistryPlaces.SubKeys(context, hive, key))
            {
                using var app = context.OpenKey(hive, $@"{key}\{name}");
                if (app is not null && DeadUninstallEntry(app, targets) is { } missing)
                    yield return Make("uninstall", hive, $@"{key}\{name}", null, missing, RegistryPlaces.Text(app, "DisplayName") ?? name);
            }
    }

    private IEnumerable<Finding> AppPaths()
    {
        foreach (var (hive, key) in RegistryPlaces.AppPaths)
            foreach (string name in RegistryPlaces.SubKeys(context, hive, key))
            {
                using var app = context.OpenKey(hive, $@"{key}\{name}");
                if (targets.Missing(RegistryPlaces.Text(app, null)) is { } missing) yield return Make("apppaths", hive, $@"{key}\{name}", null, missing, name);
            }
    }

    /// <summary>Verbs directly below a "shell" key: shell\Name\command.</summary>
    private IEnumerable<Finding> Commands((RegistryHive, string)[] places, string category)
    {
        foreach (var (hive, key) in places)
            foreach (string verb in RegistryPlaces.SubKeys(context, hive, key))
            {
                using var command = context.OpenKey(hive, $@"{key}\{verb}\command");
                if (targets.Missing(RegistryPlaces.Text(command, null)) is { } missing) yield return Make(category, hive, $@"{key}\{verb}", null, missing, verb);
            }
    }

    private IEnumerable<Finding> OpenWith()
    {
        foreach (var (hive, key) in RegistryPlaces.OpenWith)
            foreach (string app in RegistryPlaces.SubKeys(context, hive, key))
            {
                // Only when every command of the program is dead.
                string? missing = null;
                bool alive = false;
                foreach (string verb in RegistryPlaces.SubKeys(context, hive, $@"{key}\{app}\shell"))
                {
                    using var command = context.OpenKey(hive, $@"{key}\{app}\shell\{verb}\command");
                    if (command is null) continue;
                    if (targets.Missing(RegistryPlaces.Text(command, null)) is { } m) missing ??= m;
                    else alive = true;
                }
                if (missing is not null && !alive) yield return Make("openwith", hive, $@"{key}\{app}", null, missing, app);
            }
    }

    private IEnumerable<Finding> ComClasses()
    {
        foreach (var (hive, key) in RegistryPlaces.ClassIds)
            foreach (string id in RegistryPlaces.SubKeys(context, hive, key))
            {
                string? missing = null;
                bool alive = false;
                foreach (string server in RegistryPlaces.ComServers)
                {
                    using var com = context.OpenKey(hive, $@"{key}\{id}\{server}");
                    if (com is null) continue;
                    if (targets.Missing(RegistryPlaces.Text(com, null)) is { } m) missing ??= m;
                    else alive = true;
                }
                if (missing is null || alive) continue;
                using var cls = context.OpenKey(hive, $@"{key}\{id}");
                string? name = RegistryPlaces.Text(cls, null);
                yield return Make("com", hive, $@"{key}\{id}", null, missing, string.IsNullOrWhiteSpace(name) || name.StartsWith('@') ? id : name);
            }
    }

    /// <summary>
    /// The last check before something is removed from the registry, like PathGuard for files: only single entries below
    /// the places above, never such a place itself.
    /// </summary>
    internal static bool MayRemove(RegistryFinding f)
    {
        if (f.SubKey.Contains(@"\\", StringComparison.Ordinal) || f.SubKey.EndsWith('\\')) return false;
        bool Is((RegistryHive Hive, string Key)[] places, string key) =>
            places.Any(p => p.Hive == f.Hive && p.Key.Equals(key, StringComparison.OrdinalIgnoreCase));

        if (f.ValueName is not null)
            return f.ValueName.Length > 0 && Is([.. RegistryPlaces.Run, .. RegistryPlaces.Compatibility, .. RegistryPlaces.MuiCache, .. RegistryPlaces.SharedDlls,
                .. RegistryPlaces.InstallerFolders, .. RegistryPlaces.Firewall], f.SubKey);

        int last = f.SubKey.LastIndexOf('\\');
        return last > 0 && Is([.. RegistryPlaces.Uninstall, .. RegistryPlaces.AppPaths, .. RegistryPlaces.Menus, .. RegistryPlaces.OpenWith, .. RegistryPlaces.ClassIds], f.SubKey[..last]);
    }
}
