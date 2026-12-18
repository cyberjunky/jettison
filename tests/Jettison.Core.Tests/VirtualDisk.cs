using System.Runtime.InteropServices;

namespace Jettison.Core.Tests;

/// <summary>Makes an empty .vhdx that grows when it is used, as WSL does.</summary>
internal static partial class VirtualDisk
{
    [StructLayout(LayoutKind.Sequential)]
    private struct StorageType { public uint DeviceId; public Guid VendorId; }

    [StructLayout(LayoutKind.Sequential)]
    private struct Parameters
    {
        public int Version;
        public Guid UniqueId;
        public ulong MaximumSize;
        public uint BlockSize, SectorSize;
        public nint ParentPath, SourcePath;
    }

    [LibraryImport("virtdisk.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int CreateVirtualDisk(in StorageType type, string path, uint access, nint security, uint flags, uint providerFlags, in Parameters parameters, nint overlapped, out nint disk);

    [LibraryImport("kernel32.dll")]
    private static partial int CloseHandle(nint handle);

    public static void Create(string path, long size)
    {
        var type = new StorageType { DeviceId = 3, VendorId = new Guid("EC984AEC-A0F9-47e9-901F-71415A66345B") };
        var parameters = new Parameters { Version = 1, MaximumSize = (ulong)size, SectorSize = 512 };
        int error = CreateVirtualDisk(type, path, 0x00100000, 0, 0, 0, parameters, 0, out nint disk);
        if (error != 0) throw new System.ComponentModel.Win32Exception(error);
        _ = CloseHandle(disk);
    }
}
