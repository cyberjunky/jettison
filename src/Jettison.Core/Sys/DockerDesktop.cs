using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.Win32;

namespace Jettison.Core.Sys;

/// <summary>The file on this PC that holds everything of Docker: images, containers, volumes and the build cache.</summary>
public sealed record DockerDisk(string Path, long Size);

/// <summary>
/// Docker Desktop itself. What Docker removes only becomes free inside its disk file: the file stays as large as it was.
/// To give the space back to Windows, Docker Desktop has to stop for a moment so that the file can be made smaller.
/// </summary>
public class DockerDesktop
{
    private const string Distributions = @"Software\Microsoft\Windows\CurrentVersion\Lxss";
    private static readonly string[] Processes = ["Docker Desktop", "com.docker.backend"];
    private static readonly TimeSpan StopTime = TimeSpan.FromMinutes(2), ReleaseTime = TimeSpan.FromSeconds(90);

    /// <summary>The disk file of the WSL 2 engine, or null. WSL knows where it is, also when the user moved it.</summary>
    public virtual DockerDisk? FindDisk(CleanContext context)
    {
        string? old = null;
        using var all = context.OpenKey(RegistryHive.CurrentUser, Distributions);
        foreach (string id in all?.GetSubKeyNames() ?? [])
        {
            using var key = all!.OpenSubKey(id);
            if (key?.GetValue("BasePath") is not string folder || folder.Length < 4) continue;
            if (folder.StartsWith(@"\\?\", StringComparison.Ordinal)) folder = folder[4..];
            switch (key.GetValue("DistributionName") as string)
            {
                case "docker-desktop" when Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(folder)) is { } parent:
                    if (Disk(Path.Combine(parent, "disk", "docker_data.vhdx")) is { } disk) return disk;
                    break;
                case "docker-desktop-data":   // until 2024
                    old = Path.Combine(folder, key.GetValue("VhdFileName") as string ?? "ext4.vhdx");
                    break;
            }
        }
        return old is null ? null : Disk(old);
    }

    private static DockerDisk? Disk(string path)
    {
        var file = new FileInfo(path);
        // Windows cannot compact a sparse file, and does not need to: that gives space back by itself.
        return file.Exists && (file.Attributes & (FileAttributes.SparseFile | FileAttributes.ReparsePoint)) == 0 ? new DockerDisk(path, file.Length) : null;
    }

    /// <summary>True only if the settings say that Docker uses WSL 2.</summary>
    public virtual bool UsesWsl(CleanContext context)
    {
        try
        {
            using var settings = JsonDocument.Parse(File.ReadAllText(Path.Combine(context["APPDATA"], "Docker", "settings-store.json")));
            if (settings.RootElement.TryGetProperty("EngineTypeWindows", out var engine)) return engine.ValueKind == JsonValueKind.String && engine.GetString() == "wsl2";
            return settings.RootElement.TryGetProperty("WslEngineEnabled", out var wsl) && wsl.ValueKind == JsonValueKind.True;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException) { return false; }
    }

    /// <summary>
    /// Makes the disk file as small as it can be. Stops Docker Desktop if it runs, and starts it again afterwards, whatever happens.
    /// Returns the bytes that Windows got back, or null with the reason why nothing was done.
    /// </summary>
    public (long? Freed, string Why) Shrink(CleanContext context, string path, CancellationToken ct)
    {
        string? app = null;
        bool wasRunning = IsRunning();
        if (wasRunning && Stop(context, out app, ct) is { } problem) { Restart(); return (null, problem); }
        try
        {
            if (!WaitUntilFree(path, ct)) return (null, "Windows (WSL) still uses the disk file of Docker; try again later or after a restart");
            long before = new FileInfo(path).Length;
            if (Compact(path) is { } failed) return (null, failed);
            return (Math.Max(0, before - new FileInfo(path).Length), "");
        }
        finally { Restart(); }

        void Restart() { if (app is not null) Start(app); }
    }

    public virtual bool IsRunning() => Find() is not null;

    /// <summary>The folder of the running Docker Desktop, or "" if Windows does not tell. Null if it does not run.</summary>
    private static string? Find()
    {
        string? found = null;
        foreach (string name in Processes)
            foreach (var process in Process.GetProcessesByName(name))
                using (process)
                {
                    found ??= "";
                    try
                    {
                        // <folder>\Docker Desktop.exe, <folder>\frontend\Docker Desktop.exe, <folder>\resources\com.docker.backend.exe
                        for (string? folder = Path.GetDirectoryName(process.MainModule?.FileName); folder is not null; folder = Path.GetDirectoryName(folder))
                            if (File.Exists(Cli(folder)) && File.Exists(App(folder))) return folder;
                    }
                    catch (Exception ex) when (ex is Win32Exception or InvalidOperationException) { }   // no access, or it just ended
                }
        return found;
    }

    private static string Cli(string folder) => Path.Combine(folder, "resources", "bin", "docker.exe");
    private static string App(string folder) => Path.Combine(folder, "Docker Desktop.exe");

    /// <summary>Asks Docker Desktop to stop. Returns the problem, or null. <paramref name="app"/> is what to start again afterwards.</summary>
    protected virtual string? Stop(CleanContext context, out string? app, CancellationToken ct)
    {
        app = null;
        const string byHand = "quit Docker Desktop from its icon in the notification area, and try again";
        if (Find() is not { Length: > 0 } folder) return byHand;
        // Docker can be installed in a folder that every program can write to. Never run anything from there as administrator.
        if (context.IsElevated && !PathGuard.IsInside(folder, context["PROGRAMFILES"])) return byHand;

        ct.ThrowIfCancellationRequested();
        app = App(folder);
        try
        {
            using var stop = Process.Start(new ProcessStartInfo(Cli(folder), "desktop stop") { CreateNoWindow = true, UseShellExecute = false });
            if (stop is null) return byHand;
            if (!stop.WaitForExit(StopTime)) { stop.Kill(); return "Docker Desktop did not stop"; }
            // Older versions do not know this command. Then it still runs, and there is nothing to start again.
            if (stop.ExitCode != 0 && IsRunning()) { app = null; return byHand; }
            return null;
        }
        catch (Win32Exception) { app = null; return byHand; }
    }

    /// <summary>Through Explorer, so Docker Desktop does not run as administrator when this app does.</summary>
    protected virtual void Start(string app)
    {
        try { Process.Start(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"), $"\"{app}\"")?.Dispose(); }
        catch (Win32Exception) { }
    }

    /// <summary>WSL lets go of the file a while after Docker stopped. Other Linux systems keep running, so WSL is not shut down for it.</summary>
    private static bool WaitUntilFree(string path, CancellationToken ct)
    {
        for (var clock = Stopwatch.StartNew(); ; ct.WaitHandle.WaitOne(500))
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                using var file = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
                return true;
            }
            catch (IOException) when (File.Exists(path) && clock.Elapsed < ReleaseTime) { }
            catch (IOException) { return false; }
        }
    }

    /// <summary>Windows drops the blocks that the file system inside no longer uses. Nothing that is in use changes. Returns the problem, or null.</summary>
    protected virtual string? Compact(string path)
    {
        const uint metadataOperations = 0x00200000;   // VIRTUAL_DISK_ACCESS_METAOPS
        var type = default(Native.VIRTUAL_STORAGE_TYPE);   // unknown: look at the file
        uint error = Native.OpenVirtualDisk(type, path, metadataOperations, 0, 0, out nint disk);
        if (error == 0)
        {
            error = Native.CompactVirtualDisk(disk, 0, 0, 0);
            Native.CloseHandle(disk);
        }
        return error == 0 ? null : "the disk file could not be made smaller: " + Marshal.GetPInvokeErrorMessage((int)error).Trim();
    }
}
