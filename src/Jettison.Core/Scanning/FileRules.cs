using Jettison.Core.Model;

namespace Jettison.Core.Scanning;

public enum MinimumAge { None, Temporary, Log }

/// <summary>
/// Files to look for. <paramref name="Path"/> may contain %VARIABLES% and one or more folder names with *.
/// The name matched by the first * becomes the title of the finding (a browser profile, an app).
/// </summary>
public sealed record Target(string Path, string Files = "*", bool Recurse = true)
{
    /// <summary>The path is one file instead of a folder.</summary>
    public bool SingleFile { get; init; }
    public string? Title { get; init; }
    public string[] Processes { get; init; } = [];
}

public sealed record FileRule(Category Category, params Target[] Targets)
{
    public MinimumAge Age { get; init; }

    /// <summary>The folder matched by * is named after the program, so do nothing while a program with that name runs.</summary>
    public bool ProcessFromName { get; init; }
}

/// <summary>
/// The kinds of files the app removes. To add one: add a rule here. The rules are our own; what to look for was
/// compared with BleachBit, Winapp2 and Windows' own Disk Cleanup and Storage settings.
/// </summary>
public static class FileRules
{
    private const string Windows = "Windows", Logs = "Logs and reports", Browsers = "Web browsers", Apps = "Apps", Developer = "Developer tools";

    private static Category Cat(string id, string group, string name, string description, string glyph, Safety safety = Safety.Safe,
        bool on = true, bool admin = false, bool rebuildable = true) =>
        new(id, CleanArea.Files, group, name, description, safety) { OnByDefault = on, NeedsAdmin = admin, Rebuildable = rebuildable, Glyph = glyph };

    /// <summary>Where Chromium keeps files it can make again, relative to a profile.</summary>
    private static readonly string[] ChromiumProfileCaches =
        [@"Cache\Cache_Data", "Code Cache", "GPUCache", "DawnCache", "DawnGraphiteCache", "DawnWebGPUCache", @"Service Worker\ScriptCache"];

    private static readonly string[] ChromiumSharedCaches =
        ["ShaderCache", "GrShaderCache", "GraphiteDawnCache", "GPUPersistentCache", "component_crx_cache", "extensions_crx_cache"];

    private static FileRule Chromium(string id, string name, string userData, string process)
    {
        var targets = ChromiumSharedCaches.Select(c => new Target($@"{userData}\{c}") { Title = "Shared by all profiles", Processes = [process] })
            .Concat(ChromiumProfileCaches.Select(c => new Target($@"{userData}\*\{c}") { Processes = [process] }))
            .Append(new Target($@"{userData}\Crashpad\reports") { Title = "Crash reports", Processes = [process] });
        return new FileRule(Cat("browser." + id, Browsers, name, "Copies of web pages and images. History, cookies and passwords are kept.", ""), [.. targets]);
    }

    public static IReadOnlyList<FileRule> All { get; } =
    [
        // ---- Windows
        new(Cat("windows.temp", Windows, "Temporary files", "Files that programs left in your temporary folder.", ""),
            new Target("%TEMP%")) { Age = MinimumAge.Temporary },
        new(Cat("windows.systemtemp", Windows, "Temporary files of Windows", "Files that Windows and its services left in the system's temporary folder.", "", admin: true),
            new Target(@"%WINDIR%\Temp")) { Age = MinimumAge.Temporary },
        new(Cat("windows.updates", Windows, "Windows Update downloads", "Old downloaded updates. Windows downloads them again if it needs them.", "", admin: true),
            new Target(@"%WINDIR%\SoftwareDistribution\Download")) { Age = MinimumAge.Temporary },
        new(Cat("windows.delivery", Windows, "Delivery Optimization files", "Updates kept to share with other PCs.", "", admin: true),
            new Target(@"%WINDIR%\ServiceProfiles\NetworkService\AppData\Local\Microsoft\Windows\DeliveryOptimization\Cache")),
        new(Cat("windows.thumbnails", Windows, "Thumbnails", "Small previews of pictures and videos. File Explorer makes them again.", ""),
            new Target(@"%LOCALAPPDATA%\Microsoft\Windows\Explorer", "thumbcache_*.db", Recurse: false)),
        new(Cat("windows.shaders", Windows, "Graphics shader caches", "Made by games and apps. They are built again, which can make the first start of a game slower.", ""),
            new Target(@"%LOCALAPPDATA%\D3DSCache") { Title = "DirectX" },
            new Target(@"%LOCALAPPDATA%\NVIDIA\DXCache") { Title = "NVIDIA" },
            new Target(@"%LOCALAPPDATA%\NVIDIA\GLCache") { Title = "NVIDIA" },
            new Target(@"%LOCALLOW%\NVIDIA\PerDriverVersion\DXCache") { Title = "NVIDIA" },
            new Target(@"%LOCALAPPDATA%\AMD\DxCache") { Title = "AMD" },
            new Target(@"%LOCALAPPDATA%\AMD\DxcCache") { Title = "AMD" },
            new Target(@"%LOCALAPPDATA%\AMD\GLCache") { Title = "AMD" },
            new Target(@"%LOCALAPPDATA%\AMD\VkCache") { Title = "AMD" },
            new Target(@"%LOCALLOW%\Intel\ShaderCache") { Title = "Intel" }),
        new(Cat("windows.inetcache", Windows, "Temporary internet files", "Web content stored by Windows and older apps.", ""),
            new Target(@"%LOCALAPPDATA%\Microsoft\Windows\INetCache")) { Age = MinimumAge.Temporary },

        // ---- Logs and reports
        new(Cat("logs.errorreports", Logs, "Windows error reports", "Reports about programs that stopped working.", "", rebuildable: false),
            new Target(@"%LOCALAPPDATA%\Microsoft\Windows\WER\ReportArchive") { Title = "Your error reports" },
            new Target(@"%LOCALAPPDATA%\Microsoft\Windows\WER\ReportQueue") { Title = "Your error reports" }),
        new(Cat("logs.systemerrorreports", Logs, "Windows error reports (system)", "Error reports of Windows and its services.", "", admin: true, rebuildable: false),
            new Target(@"%PROGRAMDATA%\Microsoft\Windows\WER\ReportArchive") { Title = "System error reports" },
            new Target(@"%PROGRAMDATA%\Microsoft\Windows\WER\ReportQueue") { Title = "System error reports" }),
        new(Cat("logs.dumps", Logs, "Crash dumps of programs", "Memory of crashed programs, only useful to their developers.", ""),
            new Target(@"%LOCALAPPDATA%\CrashDumps", "*.dmp")),
        new(Cat("logs.systemdumps", Logs, "Crash dumps of Windows", "Memory saved after a blue screen. Keep them if you are still looking for the cause.", "", Safety.Review, on: false, admin: true),
            new Target(@"%WINDIR%\MEMORY.DMP") { SingleFile = true },
            new Target(@"%WINDIR%\Minidump", "*.dmp"),
            new Target(@"%WINDIR%\LiveKernelReports", "*.dmp")),
        new(Cat("logs.windows", Logs, "Old Windows logs", "Logs of Windows Update, setup and maintenance.", "", admin: true, rebuildable: false),
            new Target(@"%WINDIR%\Logs", "*.log"), new Target(@"%WINDIR%\Logs", "*.etl"), new Target(@"%WINDIR%\Logs", "*.cab"),
            new Target(@"%WINDIR%\Panther", "*.log"), new Target(@"%WINDIR%\System32\LogFiles\HTTPERR", "*.log"),
            new Target(@"%PROGRAMDATA%\USOShared\Logs", "*.etl")) { Age = MinimumAge.Log },
        // "Old app logs" comes from LogScanner: it looks through the folders of all apps.

        // ---- Browsers
        Chromium("edge", "Microsoft Edge", @"%LOCALAPPDATA%\Microsoft\Edge\User Data", "msedge"),
        Chromium("chrome", "Google Chrome", @"%LOCALAPPDATA%\Google\Chrome\User Data", "chrome"),
        Chromium("brave", "Brave", @"%LOCALAPPDATA%\BraveSoftware\Brave-Browser\User Data", "brave"),
        Chromium("vivaldi", "Vivaldi", @"%LOCALAPPDATA%\Vivaldi\User Data", "vivaldi"),
        Chromium("chromium", "Chromium", @"%LOCALAPPDATA%\Chromium\User Data", "chrome"),
        new(Cat("browser.opera", Browsers, "Opera", "Copies of web pages and images. History, cookies and passwords are kept.", ""),
            [.. ChromiumProfileCaches.Select(c => new Target($@"%LOCALAPPDATA%\Opera Software\*\{c}") { Processes = ["opera"] }),
             .. ChromiumProfileCaches.Select(c => new Target($@"%APPDATA%\Opera Software\*\{c}") { Processes = ["opera"] })]),
        new(Cat("browser.firefox", Browsers, "Mozilla Firefox", "Copies of web pages and images. History, cookies and passwords are kept.", ""),
            new Target(@"%LOCALAPPDATA%\Mozilla\Firefox\Profiles\*\cache2") { Processes = ["firefox"] },
            new Target(@"%LOCALAPPDATA%\Mozilla\Firefox\Profiles\*\startupCache") { Processes = ["firefox"] },
            new Target(@"%LOCALAPPDATA%\Mozilla\Firefox\Profiles\*\shader-cache") { Processes = ["firefox"] },
            new Target(@"%APPDATA%\Mozilla\Firefox\Crash Reports\submitted") { Title = "Crash reports", Processes = ["firefox"] }),

        // ---- Apps
        new(Cat("apps.electron", Apps, "Caches of desktop apps", "Cached web content of apps such as Discord, Slack and Visual Studio Code. Your data and sign-in are kept.", ""),
            [.. ChromiumProfileCaches.Select(c => new Target($@"%APPDATA%\*\{c}")),
             .. ChromiumProfileCaches.Select(c => new Target($@"%APPDATA%\*\Partitions\*\{c}")),
             new Target(@"%APPDATA%\*\Crashpad\reports"), new Target(@"%APPDATA%\*\CachedData"), new Target(@"%APPDATA%\*\CachedExtensionVSIXs")])
            { ProcessFromName = true },
        new(Cat("apps.updaters", Apps, "Installers left by app updates", "Already installed updates that the app's updater did not remove.", ""),
            new Target(@"%LOCALAPPDATA%\*-updater\pending"),
            new Target(@"%LOCALAPPDATA%\SquirrelTemp") { Title = "Squirrel" }) { Age = MinimumAge.Temporary },
        new(Cat("apps.media", Apps, "Caches of media and game apps", "Downloaded artwork, web content and previews of Steam, Epic Games and Adobe.", ""),
            new Target(@"%LOCALAPPDATA%\Steam\htmlcache\Default\Cache") { Title = "Steam", Processes = ["steam"] },
            new Target(@"%LOCALAPPDATA%\EpicGamesLauncher\Saved\webcache") { Title = "Epic Games", Processes = ["EpicGamesLauncher"] },
            new Target(@"%APPDATA%\Adobe\Common\Media Cache Files") { Title = "Adobe", Processes = ["Adobe Premiere Pro", "AfterFX"] }),

        // ---- Developer tools
        new(Cat("dev.packages", Developer, "Package download caches", "Packages kept by npm, NuGet, pip, Yarn, pnpm, Gradle and Cargo. They are downloaded again when you build.", "", Safety.Review, on: false),
            new Target(@"%LOCALAPPDATA%\npm-cache\_cacache") { Title = "npm", Processes = ["npm"] },
            new Target(@"%LOCALAPPDATA%\NuGet\v3-cache") { Title = "NuGet" },
            new Target(@"%LOCALAPPDATA%\pip\cache") { Title = "pip", Processes = ["pip"] },
            new Target(@"%LOCALAPPDATA%\Yarn\Cache") { Title = "Yarn" },
            new Target(@"%LOCALAPPDATA%\pnpm-cache") { Title = "pnpm" },
            new Target(@"%USERPROFILE%\.gradle\caches") { Title = "Gradle", Processes = ["java"] },
            new Target(@"%USERPROFILE%\.cargo\registry\cache") { Title = "Cargo", Processes = ["cargo"] }),
        new(Cat("dev.build", Developer, "Build caches", "Compiled output kept by Go and Visual Studio. The next build takes longer.", "", Safety.Review, on: false),
            new Target(@"%LOCALAPPDATA%\go-build") { Title = "Go", Processes = ["go"] },
            new Target(@"%LOCALAPPDATA%\Microsoft\VisualStudio\*\ComponentModelCache") { Processes = ["devenv"] }),
    ];
}
