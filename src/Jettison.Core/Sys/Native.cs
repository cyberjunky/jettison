using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Jettison.Core.Sys;

/// <summary>The few Win32 calls the library needs, source-generated with LibraryImport.</summary>
internal static unsafe partial class Native
{
    public const uint DELETE = 0x00010000, FILE_READ_ATTRIBUTES = 0x80, GENERIC_READ = 0x80000000;
    public const uint FILE_SHARE_READ = 1, FILE_SHARE_ALL = 7, OPEN_EXISTING = 3;
    public const uint FILE_FLAG_BACKUP_SEMANTICS = 0x02000000, FILE_FLAG_OPEN_REPARSE_POINT = 0x00200000;
    public const int FileDispositionInfoEx = 21;
    public const uint DISPOSITION_DELETE = 0x1, DISPOSITION_POSIX = 0x2, DISPOSITION_IGNORE_READONLY = 0x10;
    public const int ERROR_FILE_NOT_FOUND = 2, ERROR_PATH_NOT_FOUND = 3, ERROR_ACCESS_DENIED = 5,
        ERROR_SHARING_VIOLATION = 32, ERROR_LOCK_VIOLATION = 33, ERROR_DIR_NOT_EMPTY = 145;

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    public struct BY_HANDLE_FILE_INFORMATION
    {
        public uint Attributes;
        public long CreationTime, LastAccessTime, LastWriteTime;
        public uint VolumeSerialNumber, SizeHigh, SizeLow, NumberOfLinks, IndexHigh, IndexLow;
        public readonly long Size => ((long)SizeHigh << 32) | SizeLow;
    }

    [LibraryImport("kernel32.dll", EntryPoint = "CreateFileW", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    public static partial SafeFileHandle CreateFile(string name, uint access, uint share, nint security, uint disposition, uint flags, nint template);

    [LibraryImport("kernel32.dll", EntryPoint = "GetFinalPathNameByHandleW", SetLastError = true)]
    public static partial uint GetFinalPathNameByHandle(SafeFileHandle file, char* path, uint length, uint flags);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool GetFileInformationByHandle(SafeFileHandle file, out BY_HANDLE_FILE_INFORMATION info);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool SetFileInformationByHandle(SafeFileHandle file, int infoClass, in uint info, uint size);

    [LibraryImport("kernel32.dll", EntryPoint = "GetFileAttributesW", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    public static partial uint GetFileAttributes(string name);

    [LibraryImport("kernel32.dll", EntryPoint = "QueryDosDeviceW", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    public static partial uint QueryDosDevice(string name, char* target, uint length);

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool CloseHandle(nint handle);

    [StructLayout(LayoutKind.Sequential)]
    public struct VIRTUAL_STORAGE_TYPE { public uint DeviceId; public Guid VendorId; }

    [LibraryImport("virtdisk.dll", StringMarshalling = StringMarshalling.Utf16)]
    public static partial uint OpenVirtualDisk(in VIRTUAL_STORAGE_TYPE type, string path, uint access, uint flags, nint parameters, out nint disk);

    [LibraryImport("virtdisk.dll")]
    public static partial uint CompactVirtualDisk(nint disk, uint flags, nint parameters, nint overlapped);

    [StructLayout(LayoutKind.Sequential)]
    public struct SHFILEOPSTRUCT
    {
        public nint Window;
        public uint Operation;
        public char* From, To;
        public ushort Flags;
        public int Aborted;
        public nint NameMappings;
        public char* ProgressTitle;
    }

    [LibraryImport("shell32.dll", EntryPoint = "SHFileOperationW")]
    public static partial int SHFileOperation(ref SHFILEOPSTRUCT operation);

    [LibraryImport("kernel32.dll", EntryPoint = "GetCompressedFileSizeW", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    public static partial uint GetCompressedFileSize(string name, out uint high);

    [StructLayout(LayoutKind.Sequential)]
    public struct SHQUERYRBINFO { public uint cbSize; public long Size, Count; }

    [LibraryImport("shell32.dll", EntryPoint = "SHQueryRecycleBinW", StringMarshalling = StringMarshalling.Utf16)]
    public static partial int SHQueryRecycleBin(string? root, ref SHQUERYRBINFO info);

    [LibraryImport("shell32.dll", EntryPoint = "SHEmptyRecycleBinW", StringMarshalling = StringMarshalling.Utf16)]
    public static partial int SHEmptyRecycleBin(nint hwnd, string? root, uint flags);
}

public static class RecycleBin
{
    public static (long Size, int Count) Query()
    {
        var info = new Native.SHQUERYRBINFO { cbSize = (uint)Marshal.SizeOf<Native.SHQUERYRBINFO>() };
        return Native.SHQueryRecycleBin(null, ref info) == 0 ? (info.Size, (int)Math.Min(info.Count, int.MaxValue)) : (0, 0);
    }

    /// <summary>Empties the recycle bins of this user on all drives, without Windows' own questions and progress.</summary>
    public static bool Empty() => Native.SHEmptyRecycleBin(0, null, 0x1 | 0x2 | 0x4) == 0;

    /// <summary>
    /// Moves one file to the Recycle Bin. If Windows can only delete it for good, for example because it is larger than
    /// the bin, Windows asks the user first. Returns false if the file stays.
    /// </summary>
    public static unsafe bool Move(string path, nint window)
    {
        const uint delete = 3;
        const ushort silent = 0x4, noConfirmation = 0x10, allowUndo = 0x40, noErrors = 0x400, warnIfForGood = 0x4000;
        fixed (char* from = path + "\0\0")   // a list that ends with an empty name
        {
            var operation = new Native.SHFILEOPSTRUCT
            {
                Window = window, Operation = delete, From = from, Flags = silent | noConfirmation | allowUndo | noErrors | warnIfForGood,
            };
            return Native.SHFileOperation(ref operation) == 0 && operation.Aborted == 0 && !File.Exists(path);
        }
    }
}
