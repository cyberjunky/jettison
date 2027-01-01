using System.Security.Principal;
using System.Text.RegularExpressions;
using Jettison.Core.Config;
using Microsoft.Win32;

namespace Jettison.Core.Sys;

/// <summary>
/// Everything the scanners and the cleaner know about the PC: where the folders are, and how to open the registry.
/// The tests and the demo mode replace it with a sandbox, so the real code runs without touching the real system.
/// </summary>
public sealed partial class CleanContext
{
    private readonly Dictionary<string, string> _variables;
    private readonly string? _registrySandbox;

    private CleanContext(Dictionary<string, string> variables, Settings settings, bool elevated, string? registrySandbox)
    {
        _variables = variables;
        Settings = settings;
        IsElevated = elevated;
        _registrySandbox = registrySandbox;
    }

    public Settings Settings { get; }
    public bool IsElevated { get; }
    public bool IsSandbox => _registrySandbox is not null;

    /// <summary>Folders with the user's own files. Nothing in here is ever removed (except broken shortcuts).</summary>
    public required IReadOnlyList<string> PersonalFolders { get; init; }

    /// <summary>Jettison' own data.</summary>
    public required IReadOnlyList<string> OwnFolders { get; init; }

    /// <summary>Null in a sandbox, unless a test supplies one.</summary>
    public DockerEngine? Docker { get; init; }

    /// <summary>Null in a sandbox, unless a test supplies one.</summary>
    public DockerDesktop? DockerDesktop { get; init; }

    public string this[string variable] => _variables.TryGetValue(variable, out var v) ? v : "";
    public string Windows => this["WINDIR"];

    public static bool ProcessIsElevated { get; } = IsAdministrator();

    private static bool IsAdministrator()
    {
        using var identity = WindowsIdentity.GetCurrent();
        return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
    }

    public static CleanContext ForThisPc(Settings settings, IReadOnlyList<string> ownFolders)
    {
        var vars = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (System.Collections.DictionaryEntry e in Environment.GetEnvironmentVariables())
            vars[(string)e.Key] = (string?)e.Value ?? "";

        static string Folder(Environment.SpecialFolder f) => Environment.GetFolderPath(f);
        vars["WINDIR"] = vars["SystemRoot"] = Folder(Environment.SpecialFolder.Windows);
        vars["LOCALAPPDATA"] = Folder(Environment.SpecialFolder.LocalApplicationData);
        vars["APPDATA"] = Folder(Environment.SpecialFolder.ApplicationData);
        vars["PROGRAMDATA"] = vars["ALLUSERSPROFILE"] = Folder(Environment.SpecialFolder.CommonApplicationData);
        vars["USERPROFILE"] = Folder(Environment.SpecialFolder.UserProfile);
        vars["PROGRAMFILES"] = vars["ProgramW6432"] = Folder(Environment.SpecialFolder.ProgramFiles);
        vars["PROGRAMFILES(X86)"] = Folder(Environment.SpecialFolder.ProgramFilesX86);
        vars["LOCALLOW"] = Path.Combine(vars["USERPROFILE"], "AppData", "LocalLow");
        vars["TEMP"] = Path.GetTempPath();
        vars["STARTMENU"] = Folder(Environment.SpecialFolder.StartMenu);
        vars["COMMONSTARTMENU"] = Folder(Environment.SpecialFolder.CommonStartMenu);
        vars["DESKTOP"] = Folder(Environment.SpecialFolder.DesktopDirectory);
        vars["COMMONDESKTOP"] = Folder(Environment.SpecialFolder.CommonDesktopDirectory);

        var personal = new List<string>
        {
            Folder(Environment.SpecialFolder.MyDocuments), vars["DESKTOP"], vars["COMMONDESKTOP"],
            Folder(Environment.SpecialFolder.MyPictures), Folder(Environment.SpecialFolder.MyMusic),
            Folder(Environment.SpecialFolder.MyVideos), Folder(Environment.SpecialFolder.CommonDocuments),
            Path.Combine(vars["USERPROFILE"], "Downloads"), Path.Combine(vars["USERPROFILE"], "Saved Games"),
            Path.Combine(vars["USERPROFILE"], ".ssh"), Path.Combine(vars["USERPROFILE"], ".gnupg"),
        };
        foreach (string name in (string[])["OneDrive", "OneDriveConsumer", "OneDriveCommercial"])
            if (vars.TryGetValue(name, out var cloud)) personal.Add(cloud);

        return new CleanContext(vars, settings, ProcessIsElevated, null)
        {
            PersonalFolders = personal.Where(p => p.Length > 3).Distinct(StringComparer.OrdinalIgnoreCase).ToList(),
            OwnFolders = ownFolders,
            Docker = new DockerEngine(),
            DockerDesktop = new DockerDesktop(),
        };
    }

    /// <summary>A made-up PC inside one folder and one registry key below HKEY_CURRENT_USER.</summary>
    public static CleanContext ForSandbox(string folder, string registryKey, Settings settings, bool elevated = true, DockerEngine? docker = null,
        DockerDesktop? dockerDesktop = null)
    {
        string user = Path.Combine(folder, "Users", "Ana");
        var vars = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["WINDIR"] = Path.Combine(folder, "Windows"),
            ["SystemRoot"] = Path.Combine(folder, "Windows"),
            ["SYSTEMDRIVE"] = folder,
            ["USERPROFILE"] = user,
            ["LOCALAPPDATA"] = Path.Combine(user, "AppData", "Local"),
            ["APPDATA"] = Path.Combine(user, "AppData", "Roaming"),
            ["LOCALLOW"] = Path.Combine(user, "AppData", "LocalLow"),
            ["TEMP"] = Path.Combine(user, "AppData", "Local", "Temp"),
            ["PROGRAMDATA"] = Path.Combine(folder, "ProgramData"),
            ["PROGRAMFILES"] = Path.Combine(folder, "Program Files"),
            ["PROGRAMFILES(X86)"] = Path.Combine(folder, "Program Files (x86)"),
            ["STARTMENU"] = Path.Combine(user, "AppData", "Roaming", "Microsoft", "Windows", "Start Menu"),
            ["COMMONSTARTMENU"] = Path.Combine(folder, "ProgramData", "Microsoft", "Windows", "Start Menu"),
            ["DESKTOP"] = Path.Combine(user, "Desktop"),
            ["COMMONDESKTOP"] = Path.Combine(folder, "Users", "Public", "Desktop"),
        };
        return new CleanContext(vars, settings, elevated, registryKey)
        {
            PersonalFolders = [Path.Combine(user, "Documents"), vars["DESKTOP"], Path.Combine(user, "Downloads")],
            OwnFolders = [],
            Docker = docker,
            DockerDesktop = dockerDesktop,
        };
    }

    [GeneratedRegex("%([^%]+)%")]
    private static partial Regex VariablePattern();

    /// <summary>Replaces %NAME%. A name that is not known stays as it is.</summary>
    public string Expand(string text) => text.Contains('%')
        ? VariablePattern().Replace(text, m => _variables.TryGetValue(m.Groups[1].Value, out var v) ? v.TrimEnd('\\') : m.Value)
        : text;

    /// <summary>Opens a key in the 64-bit view; the 32-bit part is reached by its real path (WOW6432Node). Null if absent or not allowed.</summary>
    public RegistryKey? OpenKey(RegistryHive hive, string subKey, bool writable = false)
    {
        try
        {
            if (_registrySandbox is not null)
                return Registry.CurrentUser.OpenSubKey($@"{_registrySandbox}\{hive}\{subKey}", writable);
            using var root = RegistryKey.OpenBaseKey(hive, RegistryView.Registry64);
            return root.OpenSubKey(subKey, writable);
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException) { return null; }
    }

    /// <summary>Opens a key to write in, and makes it first if it does not exist. Throws if that is not allowed.</summary>
    public RegistryKey CreateKey(RegistryHive hive, string subKey)
    {
        if (_registrySandbox is not null) return Registry.CurrentUser.CreateSubKey($@"{_registrySandbox}\{hive}\{subKey}");
        using var root = RegistryKey.OpenBaseKey(hive, RegistryView.Registry64);
        return root.CreateSubKey(subKey);
    }

    /// <summary>The full name of a key as regedit shows it.</summary>
    public static string KeyName(RegistryHive hive, string subKey) =>
        (hive == RegistryHive.CurrentUser ? @"HKEY_CURRENT_USER\" : @"HKEY_LOCAL_MACHINE\") + subKey;
}
