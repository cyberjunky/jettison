using System.Buffers.Binary;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace Jettison.Core.Sys;

/// <summary>
/// The file on this PC that holds everything of Docker (WSL 2): images, containers, volumes and the build cache.
/// What Docker removes only becomes free inside this file. Windows gets the space back in two steps: the file system in it
/// tells which blocks are free, and when nobody uses the file, Windows drops those blocks. Docker lets go of the file by
/// itself a few minutes after the last container stopped, so Jettison waits for that and never stops or starts Docker.
/// </summary>
public class DockerDesktop
{
    private const string Distributions = @"Software\Microsoft\Windows\CurrentVersion\Lxss";

    /// <summary>The disk file, or null. WSL knows where it is, also when the user moved it.</summary>
    public virtual string? FindDisk(CleanContext context)
    {
        using var all = context.OpenKey(RegistryHive.CurrentUser, Distributions);
        foreach (string id in all?.GetSubKeyNames() ?? [])
        {
            using var key = all!.OpenSubKey(id);
            if (key?.GetValue("DistributionName") is not "docker-desktop" || key.GetValue("BasePath") is not string folder || folder.Length < 4) continue;
            if (folder.StartsWith(@"\\?\", StringComparison.Ordinal)) folder = folder[4..];
            if (Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(folder)) is not { } parent) continue;
            var file = new FileInfo(Path.Combine(parent, "disk", "docker_data.vhdx"));
            // Windows cannot compact a sparse file, and does not need to: that gives space back by itself.
            if (file.Exists && (file.Attributes & (FileAttributes.SparseFile | FileAttributes.ReparsePoint)) == 0) return file.FullName;
        }
        return null;
    }

    /// <summary>
    /// Lets the file system of Docker tell which blocks it no longer uses (a trim). Changes no data. Only ask this while
    /// the engine runs: otherwise WSL would start for it. Returns the problem, or null.
    /// </summary>
    public virtual string? MarkFree(CancellationToken ct)
    {
        try
        {
            var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "wsl.exe"),
                "-d docker-desktop -u root --exec /sbin/fstrim /mnt/docker-desktop-disk") { CreateNoWindow = true, UseShellExecute = false };
            using var trim = Process.Start(start);
            if (trim is null) return "WSL could not be started";
            for (var clock = Stopwatch.StartNew(); !trim.WaitForExit(200);)
            {
                if (!ct.IsCancellationRequested && clock.Elapsed < TimeSpan.FromMinutes(5)) continue;
                trim.Kill();
                return "it took too long";
            }
            return trim.ExitCode == 0 ? null : $"fstrim ended with {trim.ExitCode}";
        }
        catch (Win32Exception ex) { return ex.Message; }
    }

    /// <summary>True if neither Docker nor WSL has the file open.</summary>
    public virtual bool IsFree(string path)
    {
        try
        {
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    /// <summary>How many bytes of the file are marked as free. Also works while Docker uses it. 0 if the file is not understood.</summary>
    public virtual long Reclaimable(string path)
    {
        try
        {
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            return ReadReclaimable(file);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or OverflowException) { return 0; }
    }

    /// <summary>Reads the block table of a .vhdx ([MS-VHDX]): blocks that have a place in the file but no contents can go.</summary>
    internal static long ReadReclaimable(Stream file)
    {
        Guid tableId = new("2DC27766-F623-4200-9D64-115E9BFD4A08"), metadataId = new("8B7CA206-4790-4B9A-B8FE-575F050F886E"), parametersId = new("CAA16737-FA36-4D43-B3B6-33F0AA44E76B");
        byte[] Read(long at, int length)
        {
            byte[] data = new byte[length];
            file.Position = at;
            file.ReadExactly(data);
            return data;
        }
        static uint U32(ReadOnlySpan<byte> b) => BinaryPrimitives.ReadUInt32LittleEndian(b);
        static long I64(ReadOnlySpan<byte> b) => BinaryPrimitives.ReadInt64LittleEndian(b);

        if (!Read(0, 8).AsSpan().SequenceEqual("vhdxfile"u8)) return 0;
        byte[] regions = Read(192 * 1024, 64 * 1024);
        if (!regions.AsSpan(0, 4).SequenceEqual("regi"u8)) return 0;
        (long At, int Length) table = default, metadata = default;
        for (int i = 0; i < Math.Min(U32(regions.AsSpan(8)), 2047); i++)
        {
            var entry = regions.AsSpan(16 + i * 32, 32);
            var place = (I64(entry[16..]), checked((int)U32(entry[24..])));
            if (new Guid(entry[..16]) == tableId) table = place;
            else if (new Guid(entry[..16]) == metadataId) metadata = place;
        }
        if (table.Length is 0 or > 256 * 1024 * 1024 || metadata.Length < 64 * 1024) return 0;

        byte[] items = Read(metadata.At, 64 * 1024);
        long blockSize = 0;
        for (int i = 0; i < Math.Min((int)BinaryPrimitives.ReadUInt16LittleEndian(items.AsSpan(10)), 2047); i++)
        {
            var entry = items.AsSpan(32 + i * 32, 32);
            if (new Guid(entry[..16]) == parametersId) blockSize = U32(Read(metadata.At + U32(entry[16..]), 4));
        }

        // State 6 is in use. The rest is not, but keeps its place in the file until somebody compacts it.
        long free = 0;
        byte[] blocks = Read(table.At, table.Length);
        for (int i = 0; i + 8 <= blocks.Length; i += 8)
        {
            long block = I64(blocks.AsSpan(i));
            if ((block & 7) is 1 or 2 or 3 && (ulong)block >> 20 != 0) free += blockSize;
        }
        return free;
    }

    /// <summary>Windows drops the blocks that are marked as free. Nothing that is in use changes. Returns the problem, or null.</summary>
    public virtual string? Compact(string path)
    {
        const uint metadataOperations = 0x00200000;   // VIRTUAL_DISK_ACCESS_METAOPS
        var type = default(Native.VIRTUAL_STORAGE_TYPE);   // unknown: look at the file
        uint error = Native.OpenVirtualDisk(type, path, metadataOperations, 0, 0, out nint disk);
        if (error == 0)
        {
            error = Native.CompactVirtualDisk(disk, 0, 0, 0);
            Native.CloseHandle(disk);
        }
        return error == 0 ? null : Marshal.GetPInvokeErrorMessage((int)error).Trim();
    }
}
