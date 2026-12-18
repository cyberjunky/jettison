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
/// Giving the space back to Windows takes two steps. While Docker runs, its file system has to tell which blocks are free.
/// After the user quits Docker Desktop, Windows can drop those blocks. Jettison never starts or stops Docker itself.
/// </summary>
public class DockerDesktop
{
    private const string Distributions = @"Software\Microsoft\Windows\CurrentVersion\Lxss";
    private static readonly string[] Processes = ["Docker Desktop", "com.docker.backend"];
    private static readonly TimeSpan MarkTime = TimeSpan.FromMinutes(5), ReleaseTime = TimeSpan.FromSeconds(90);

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

    public virtual bool IsRunning()
    {
        bool found = false;
        foreach (string name in Processes)
            foreach (var process in Process.GetProcessesByName(name)) using (process) found = true;
        return found;
    }

    /// <summary>
    /// Lets the file system of Docker tell which blocks it no longer uses (a trim). Changes no data, and Docker keeps running.
    /// Returns the problem, or null.
    /// </summary>
    public virtual string? MarkFree(CancellationToken ct)
    {
        if (!IsRunning()) return "Docker Desktop is not running";   // asking WSL would start it
        // Every writable disk once. Without a disk besides the one with the system, the data was not reached.
        const string script = "seen=' '; data=0; while read -r dev dir type opts rest; do "
            + "[ \"$type\" = ext4 ] || continue; case \"$opts\" in rw|rw,*) ;; *) continue ;; esac; "
            + "case \"$seen\" in *\" $dev \"*) continue ;; esac; seen=\"$seen$dev \"; "
            + "fstrim \"$dir\" || exit 1; [ \"$dir\" = / ] || data=1; done < /proc/mounts; [ $data = 1 ]";
        try
        {
            var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "wsl.exe")) { CreateNoWindow = true, UseShellExecute = false };
            foreach (string argument in (string[])["-d", "docker-desktop", "-u", "root", "--exec", "sh", "-c", script]) start.ArgumentList.Add(argument);
            using var trim = Process.Start(start);
            if (trim is null) return "WSL could not be started";
            for (var clock = Stopwatch.StartNew(); !trim.WaitForExit(200);)
            {
                if (!ct.IsCancellationRequested && clock.Elapsed < MarkTime) continue;
                trim.Kill();
                ct.ThrowIfCancellationRequested();
                return "marking the free space took too long";
            }
            return trim.ExitCode == 0 ? null : "the free space in it could not be marked";
        }
        catch (Win32Exception) { return "WSL could not be started"; }
    }

    /// <summary>
    /// Makes the disk file smaller by the free space that is marked in it. Only when the user has quit Docker Desktop.
    /// Returns the bytes that Windows got back, or null with the reason why nothing was done.
    /// </summary>
    public (long? Freed, string Why) Shrink(string path, CancellationToken ct)
    {
        if (IsRunning()) return (null, "Docker Desktop is running");
        if (!WaitUntilFree(path, ct)) return (null, "Windows (WSL) still uses the disk file of Docker; try again later or after a restart");
        long before = new FileInfo(path).Length;
        if (Compact(path) is { } failed) return (null, failed);
        return (Math.Max(0, before - new FileInfo(path).Length), "");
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
