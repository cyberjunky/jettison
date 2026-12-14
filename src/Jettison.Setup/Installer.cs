using System.Diagnostics;
using System.IO.Compression;
using System.Net.Http;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Security.Cryptography;
using System.Security.Cryptography.Pkcs;
using System.Web.Script.Serialization;
using Microsoft.Win32;

namespace Jettison.Setup;

internal sealed class Release(Version version, string packageUrl, string signatureUrl)
{
    public Version Version { get; } = version;
    public string PackageUrl { get; } = packageUrl;
    public string SignatureUrl { get; } = signatureUrl;
}

internal sealed class SetupException(string message) : Exception(message);

/// <summary>
/// Finds, downloads, checks and installs the latest release, and removes it again. Jettison goes into Program Files:
/// it can be restarted as administrator, so other programs of the user must not be able to change it.
/// </summary>
internal static class Installer
{
    private const string Repository = "cyberjunky/jettison", Name = "Jettison", SetupFile = "JettisonSetup.exe";

#if DEBUG
    private const long NeededSpace = 1024 * 1024;
    public static string? TestFolder;
    private static string ProgramFiles => Path.Combine(TestFolder!, "Program Files");
    private static string StartMenu => Path.Combine(TestFolder!, "Start Menu");
    private static string LocalData => Path.Combine(TestFolder!, "Local");
    private static string SharedData => Path.Combine(TestFolder!, "ProgramData");
    private static RegistryKey Machine() => Registry.CurrentUser.CreateSubKey(@"Software\JettisonSetupTest");
#else
    private const long NeededSpace = 450L * 1024 * 1024;   // the new version next to the old one
    private static string ProgramFiles => Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
    private static string StartMenu => Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms);
    private static string LocalData => Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
    private static string SharedData => Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
    private static RegistryKey Machine() => RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
#endif
    private const string UninstallKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\" + Name;
    private static string AppFolder => Path.Combine(ProgramFiles, Name);
    private static string AppExe => Path.Combine(AppFolder, Name + ".exe");
    private static string ShortcutFile => Path.Combine(StartMenu, Name + ".lnk");

    /// <summary>The release signing certificate, from Directory.Build.props. Nothing else is ever installed.</summary>
    private static readonly string Thumbprint = typeof(Installer).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
        .FirstOrDefault(a => a.Key == "SigningThumbprint")?.Value ?? "";

    private static readonly HttpClient Http = CreateClient();

    private static HttpClient CreateClient()
    {
        var http = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("JettisonSetup");   // the GitHub API refuses requests without one
        return http;
    }

    // ------------------------------------------------------------------ download

    public static async Task<Release> FindLatestAsync(CancellationToken ct)
    {
        string json;
#if DEBUG
        json = File.ReadAllText(Path.Combine(TestFolder!, "release", "latest.json"));
#else
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        try
        {
            using var response = await Http.GetAsync($"https://api.github.com/repos/{Repository}/releases/latest", timeout.Token);
            response.EnsureSuccessStatusCode();
            json = await response.Content.ReadAsStringAsync();
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException && !ct.IsCancellationRequested)
        {
            throw new SetupException($"The latest version could not be looked up on GitHub. Check the internet connection.\n\n{ex.GetBaseException().Message}");
        }
#endif
        var root = (Dictionary<string, object>)new JavaScriptSerializer().DeserializeObject(json);
        string tag = (string)root["tag_name"];
        var assets = ((object[])root["assets"]).Cast<Dictionary<string, object>>()
            .ToDictionary(a => (string)a["name"], a => (string)a["browser_download_url"]);
        var version = Version.Parse(tag.TrimStart('v'));
        string package = PackageName(version);
        if (!assets.TryGetValue(package, out string url) || !assets.TryGetValue(package + ".p7s", out string signature))
            throw new SetupException($"Release {tag} has no package for this computer.");
        return new Release(version, url, signature);
    }

    private static string PackageName(Version version) => $"{Name}-{version}-win-{(IsArm64() ? "arm64" : "x64")}.zip";

    /// <summary>
    /// Downloads the package and checks that Jettison signed it. It stays in memory until it is unpacked, so there is
    /// no file that another program could change after the check.
    /// </summary>
    public static async Task<byte[]> DownloadAsync(Release release, Action<int> progress, CancellationToken ct)
    {
        try
        {
            byte[] signature = await GetAsync(release.SignatureUrl, _ => { }, ct);
            byte[] package = await GetAsync(release.PackageUrl, progress, ct);
            if (!IsSignedByUs(package, signature, PackageName(release.Version))) throw new SetupException("The download is not signed by Jettison. Nothing was installed.");
            return package;
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException) { throw new SetupException($"The download failed: {ex.GetBaseException().Message}"); }
    }

    private static async Task<byte[]> GetAsync(string url, Action<int> progress, CancellationToken ct)
    {
#if DEBUG
        if (!url.StartsWith("https:")) { progress(100); return File.ReadAllBytes(url); }
#endif
        using var response = await Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
        response.EnsureSuccessStatusCode();
        long total = response.Content.Headers.ContentLength ?? 0;
        using var body = await response.Content.ReadAsStreamAsync();
        using var memory = new MemoryStream(total is > 0 and < int.MaxValue ? (int)total : 0);
        var buffer = new byte[256 * 1024];
        int n;
        while ((n = await body.ReadAsync(buffer, 0, buffer.Length, ct)) > 0)
        {
            memory.Write(buffer, 0, n);
            if (total > 0) progress((int)(memory.Length * 100 / total));
        }
        if (total > 0 && memory.Length != total) throw new IOException("The download is incomplete.");
        return memory.ToArray();
    }

    /// <summary>
    /// The signature covers "name|SHA-256" of the package: with the name in it, an older package or one for another
    /// processor cannot be passed off as this one.
    /// </summary>
    private static bool IsSignedByUs(byte[] package, byte[] signature, string name)
    {
        if (Thumbprint.Length == 0) return false;
        try
        {
            using var sha = SHA256.Create();
            string hash = BitConverter.ToString(sha.ComputeHash(package)).Replace("-", "").ToLowerInvariant();
            var cms = new SignedCms(new ContentInfo(System.Text.Encoding.UTF8.GetBytes($"{name}|{hash}")), detached: true);
            cms.Decode(signature);
            if (cms.SignerInfos.Count != 1 || !string.Equals(cms.SignerInfos[0].Certificate?.Thumbprint, Thumbprint, StringComparison.OrdinalIgnoreCase)) return false;
            cms.CheckSignature(verifySignatureOnly: true);   // the certificate is self-signed; which one it is was checked above
            return true;
        }
        catch (CryptographicException) { return false; }
    }

    // ------------------------------------------------------------------ install

    public static Version? InstalledVersion()
    {
        using var machine = Machine();
        using var key = machine.OpenSubKey(UninstallKey);
        return File.Exists(AppExe) && Version.TryParse(key?.GetValue("DisplayVersion") as string, out var v) ? v : null;
    }

    /// <summary>Unpacks next to the installed version and then swaps the folders, so a failure never leaves half a program.</summary>
    public static void Install(byte[] package, Version version)
    {
        string fresh = AppFolder + ".new", old = AppFolder + ".old";
        Directory.CreateDirectory(ProgramFiles);
        if (new DriveInfo(Path.GetPathRoot(ProgramFiles)).AvailableFreeSpace < NeededSpace)
            throw new SetupException($"There is not enough space on drive {Path.GetPathRoot(ProgramFiles)} Setup needs {NeededSpace / 1024 / 1024} MB.");
        DeleteFolder(fresh);
        try
        {
            Unpack(package, fresh);
            if (!File.Exists(Path.Combine(fresh, Name + ".exe"))) throw new SetupException("The package is damaged. Nothing was installed.");
            File.Copy(Assembly.GetExecutingAssembly().Location, Path.Combine(fresh, SetupFile), overwrite: true);   // to uninstall with

            CloseApp();
            DeleteFolder(old);
            if (Directory.Exists(AppFolder)) Move(AppFolder, old);
            try { Move(fresh, AppFolder); }
            catch { if (Directory.Exists(old)) Directory.Move(old, AppFolder); throw; }
        }
        catch (Exception ex)
        {
            try { DeleteFolder(fresh); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            if (ex is IOException or UnauthorizedAccessException or InvalidDataException) throw new SetupException($"Jettison could not be installed.\n\n{ex.Message}");
            throw;
        }
        try { DeleteFolder(old); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }   // the next update tries again

        CreateShortcut();
        Register(version);
    }

    private static void Unpack(byte[] package, string folder)
    {
        string root = Path.GetFullPath(folder) + "\\";
        using var zip = new ZipArchive(new MemoryStream(package, writable: false), ZipArchiveMode.Read);
        foreach (var entry in zip.Entries)
        {
            string path = Path.GetFullPath(Path.Combine(root, entry.FullName));
            if (!path.StartsWith(root, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("The package is damaged.");
            if (entry.Name.Length == 0) { Directory.CreateDirectory(path); continue; }
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            using var source = entry.Open();
            using var target = new FileStream(path, FileMode.CreateNew, FileAccess.Write);
            source.CopyTo(target);
        }
    }

    private static void Move(string from, string to)
    {
        // A virus scanner or a closing app can hold a new file for a moment.
        for (int attempt = 1; ; attempt++)
            try { Directory.Move(from, to); return; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException && attempt < 10) { Thread.Sleep(500); }
    }

    /// <summary>Deletes a folder, but never follows a link in its place.</summary>
    private static void DeleteFolder(string folder)
    {
        if (!Directory.Exists(folder)) return;
        bool link = (File.GetAttributes(folder) & FileAttributes.ReparsePoint) != 0;
        Directory.Delete(folder, recursive: !link);
    }

    private static List<Process> RunningApps() => Process.GetProcessesByName(Name).Where(p =>
    {
        try { return p.MainModule.FileName.StartsWith(AppFolder + "\\", StringComparison.OrdinalIgnoreCase); }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException) { return false; }
    }).ToList();

    /// <summary>Asks the app to close, like its close button. It is never ended by force: it may be cleaning.</summary>
    private static void CloseApp()
    {
        foreach (var app in RunningApps()) using (app) app.CloseMainWindow();
        for (int i = 0; i < 40 && RunningApps().Count > 0; i++) Thread.Sleep(250);
        if (RunningApps().Count > 0) throw new SetupException("Jettison is still open. Close it and try again.");
    }

    private static void Register(Version version)
    {
        string setup = Path.Combine(AppFolder, SetupFile);
        using var machine = Machine();
        using var key = machine.CreateSubKey(UninstallKey);
        key.SetValue("DisplayName", Name);
        key.SetValue("DisplayVersion", version.ToString());
        key.SetValue("Publisher", "cyberjunky");
        key.SetValue("DisplayIcon", AppExe);
        key.SetValue("InstallLocation", AppFolder);
        key.SetValue("UninstallString", $"\"{setup}\" /uninstall");
        key.SetValue("QuietUninstallString", $"\"{setup}\" /uninstall /quiet");
        key.SetValue("URLInfoAbout", $"https://github.com/{Repository}");
        key.SetValue("NoModify", 1);
        key.SetValue("NoRepair", 1);
        key.SetValue("EstimatedSize", (int)(new DirectoryInfo(AppFolder).EnumerateFiles("*", SearchOption.AllDirectories).Sum(f => f.Length) / 1024));
    }

    private static void CreateShortcut()
    {
        Directory.CreateDirectory(StartMenu);
        object link = Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("00021401-0000-0000-C000-000000000046")));
        ((IShellLinkW)link).SetPath(AppExe);
        ((IShellLinkW)link).SetWorkingDirectory(AppFolder);
        ((IShellLinkW)link).SetDescription("Disk and registry cleaner");
        ((IPersistFile)link).Save(ShortcutFile, true);
        Marshal.FinalReleaseComObject(link);
    }

    /// <summary>Starts the app through Explorer, so it runs as the signed-in user without administrator rights.</summary>
    public static void StartApp()
    {
        string explorer = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
        Process.Start(explorer, $"\"{AppExe}\"")?.Dispose();
    }

    // ------------------------------------------------------------------ uninstall

    public static void Uninstall(bool removeData)
    {
        CloseApp();
        string self = Assembly.GetExecutingAssembly().Location;
        bool runsInside = self.StartsWith(AppFolder + "\\", StringComparison.OrdinalIgnoreCase);
        if (Directory.Exists(AppFolder))
        {
            // The program first: if a file is in use, the uninstaller and its entry stay and it can be tried again.
            foreach (string folder in Directory.GetDirectories(AppFolder)) DeleteFolder(folder);
            foreach (string file in Directory.GetFiles(AppFolder))
                if (!file.Equals(self, StringComparison.OrdinalIgnoreCase)) File.Delete(file);
            if (!runsInside) DeleteFolder(AppFolder);
        }
        foreach (string rest in new[] { AppFolder + ".old", AppFolder + ".new" }) DeleteFolder(rest);
        File.Delete(ShortcutFile);
        using (var machine = Machine()) machine.DeleteSubKeyTree(UninstallKey, throwOnMissingSubKey: false);
        DeleteFolder(Path.Combine(LocalData, Name, "update"));
        if (removeData)
        {
            DeleteFolder(Path.Combine(LocalData, Name));
            DeleteFolder(Path.Combine(SharedData, Name));
        }
        if (runsInside) DeleteSelfLater(self);
    }

    /// <summary>A running program cannot delete itself: cmd does it a few seconds after Setup has closed. Only this file and its empty folder.</summary>
    private static void DeleteSelfLater(string self)
    {
        string system = Environment.GetFolderPath(Environment.SpecialFolder.System);
        AppDomain.CurrentDomain.ProcessExit += (_, _) => Process.Start(new ProcessStartInfo(Path.Combine(system, "cmd.exe"),
            $"/d /c \"\"{system}\\ping.exe\" -n 4 127.0.0.1 >nul & del /f /q \"{self}\" & rd \"{AppFolder}\"\"")
        {
            UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = system,
        })?.Dispose();
    }

    // ------------------------------------------------------------------ Windows

    private static bool IsArm64() => IsWow64Process2(Process.GetCurrentProcess().Handle, out _, out ushort native) && native == 0xAA64;

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool IsWow64Process2(IntPtr process, out ushort processMachine, out ushort nativeMachine);

    [ComImport, Guid("000214F9-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellLinkW
    {
        void GetPath(IntPtr file, int length, IntPtr findData, uint flags);
        void GetIDList(out IntPtr list);
        void SetIDList(IntPtr list);
        void GetDescription(IntPtr name, int length);
        void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string name);
        void GetWorkingDirectory(IntPtr dir, int length);
        void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string dir);
        void GetArguments(IntPtr args, int length);
        void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string args);
        void GetHotkey(out short hotkey);
        void SetHotkey(short hotkey);
        void GetShowCmd(out int show);
        void SetShowCmd(int show);
        void GetIconLocation(IntPtr path, int length, out int icon);
        void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string path, int icon);
        void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string path, uint reserved);
        void Resolve(IntPtr hwnd, uint flags);
        void SetPath([MarshalAs(UnmanagedType.LPWStr)] string file);
    }
}
