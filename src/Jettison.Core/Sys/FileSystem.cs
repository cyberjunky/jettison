using System.ComponentModel;
using System.Runtime.InteropServices;
using Jettison.Core.Model;
using Microsoft.Win32.SafeHandles;
using static Jettison.Core.Sys.Native;

namespace Jettison.Core.Sys;

public enum Presence { Exists, Missing, Unknown }

public enum RemoveResult { Removed, AlreadyGone, InUse, Changed, Denied, NotEmpty, Failed }

/// <summary>Walking and removing files without ever following a junction or symbolic link.</summary>
public static unsafe class FileSystem
{
    private static readonly EnumerationOptions Flat = new() { IgnoreInaccessible = true, AttributesToSkip = 0, RecurseSubdirectories = false };

    public static bool IsLink(FileSystemInfo item) => (item.Attributes & FileAttributes.ReparsePoint) != 0;

    public static IEnumerable<FileSystemInfo> Children(string folder)
    {
        IEnumerator<FileSystemInfo> items;
        try { items = new DirectoryInfo(folder).EnumerateFileSystemInfos("*", Flat).GetEnumerator(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { yield break; }
        using (items)
        {
            while (true)
            {
                try { if (!items.MoveNext()) yield break; }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { yield break; }
                yield return items.Current;
            }
        }
    }

    public static IEnumerable<DirectoryInfo> Folders(string folder) => Children(folder).OfType<DirectoryInfo>().Where(d => !IsLink(d));

    /// <summary>All files and folders below a folder; parents come before their contents. Links are returned but not entered.</summary>
    public static IEnumerable<FileSystemInfo> Walk(string folder, Func<DirectoryInfo, bool>? enter = null, CancellationToken ct = default)
    {
        var pending = new Stack<string>();
        pending.Push(folder);
        while (pending.TryPop(out string? current))
        {
            ct.ThrowIfCancellationRequested();
            foreach (var item in Children(current))
            {
                yield return item;
                if (item is DirectoryInfo dir && !IsLink(dir) && (enter is null || enter(dir))) pending.Push(dir.FullName);
            }
        }
    }

    public static FileEntry Entry(FileInfo f) => new(f.FullName, f.Length, f.LastWriteTimeUtc.Ticks);

    /// <summary>
    /// Whether a path exists. "Missing" is only answered when Windows is certain: a drive that is not connected,
    /// a network path or a folder we may not look into gives "Unknown".
    /// </summary>
    public static Presence Check(string path)
    {
        if (path.Length < 3 || path[1] != ':' || path[2] != '\\' || !char.IsAsciiLetter(path[0])) return Presence.Unknown;
        if (path.AsSpan(3).IndexOfAny("<>\"|?*:") >= 0) return Presence.Unknown;
        if (GetFileAttributes(@"\\?\" + Path.GetFullPath(path)) != uint.MaxValue) return Presence.Exists;
        if (Marshal.GetLastPInvokeError() is not (ERROR_FILE_NOT_FOUND or ERROR_PATH_NOT_FOUND)) return Presence.Unknown;
        try
        {
            var drive = new DriveInfo(path[..1]);
            return LocalDisk.Is(drive) ? Presence.Missing : Presence.Unknown;
        }
        catch (Exception) { return Presence.Unknown; }
    }

    /// <summary>The real path of an existing folder: junctions, subst drives and 8.3 names resolved. Null if there is none, or it is on the network.</summary>
    public static string? Resolve(string folder)
    {
        using var handle = CreateFile(Long(folder), FILE_READ_ATTRIBUTES, FILE_SHARE_ALL, 0, OPEN_EXISTING, FILE_FLAG_BACKUP_SEMANTICS, 0);
        return handle.IsInvalid ? null : FinalPath(handle);
    }

    private static string Long(string path) => path.StartsWith(@"\\", StringComparison.Ordinal) ? path : @"\\?\" + path;

    private static string? FinalPath(SafeFileHandle handle)
    {
        Span<char> buffer = stackalloc char[1024];
        uint n;
        fixed (char* p = buffer) n = GetFinalPathNameByHandle(handle, p, (uint)buffer.Length, 0);
        if (n >= buffer.Length)
        {
            buffer = new char[n + 1];
            fixed (char* p = buffer) n = GetFinalPathNameByHandle(handle, p, (uint)buffer.Length, 0);
        }
        if (n == 0 || n >= buffer.Length) return null;
        string path = new(buffer[..(int)n]);
        return path.StartsWith(@"\\?\", StringComparison.Ordinal) && path.Length > 6 && path[5] == ':' ? path[4..] : null;
    }

    /// <summary>
    /// Removes one file, only if it is still the file that was scanned. Everything is decided on one open handle:
    /// opening it without sharing proves nobody uses it, and its real path proves that no folder on the way was
    /// replaced by a junction in the meantime (which could otherwise point an administrator at any file).
    /// </summary>
    public static RemoveResult RemoveFile(in FileEntry file)
    {
        using var handle = CreateFile(Long(file.Path), DELETE | FILE_READ_ATTRIBUTES, 0, 0, OPEN_EXISTING, FILE_FLAG_OPEN_REPARSE_POINT, 0);
        if (handle.IsInvalid) return Error(Marshal.GetLastPInvokeError());
        if (!GetFileInformationByHandle(handle, out var info)) return RemoveResult.Failed;
        if ((info.Attributes & (uint)(FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0) return RemoveResult.Changed;
        if (info.Size != file.Size || DateTime.FromFileTimeUtc(info.LastWriteTime).Ticks != file.LastWriteUtcTicks) return RemoveResult.Changed;
        return IsAt(handle, file.Path) ? MarkDeleted(handle) : RemoveResult.Changed;
    }

    /// <summary>"Removed" (it could be) if this is still the file of the scan, at its real place; otherwise what is wrong.</summary>
    public static RemoveResult CheckSame(string path, long lastWriteUtcTicks)
    {
        using var handle = CreateFile(Long(path), FILE_READ_ATTRIBUTES, FILE_SHARE_ALL, 0, OPEN_EXISTING, FILE_FLAG_OPEN_REPARSE_POINT, 0);
        if (handle.IsInvalid) return Error(Marshal.GetLastPInvokeError());
        if (!GetFileInformationByHandle(handle, out var info)) return RemoveResult.Failed;
        return (info.Attributes & (uint)(FileAttributes.Directory | FileAttributes.ReparsePoint)) == 0
            && DateTime.FromFileTimeUtc(info.LastWriteTime).Ticks == lastWriteUtcTicks && IsAt(handle, path) ? RemoveResult.Removed : RemoveResult.Changed;
    }

    /// <summary>Removes a folder if it is empty and not a link.</summary>
    public static RemoveResult RemoveEmptyFolder(string path)
    {
        using var handle = CreateFile(Long(path), DELETE | FILE_READ_ATTRIBUTES, FILE_SHARE_ALL, 0, OPEN_EXISTING,
            FILE_FLAG_BACKUP_SEMANTICS | FILE_FLAG_OPEN_REPARSE_POINT, 0);
        if (handle.IsInvalid) return Error(Marshal.GetLastPInvokeError());
        if (!GetFileInformationByHandle(handle, out var info)) return RemoveResult.Failed;
        if ((info.Attributes & (uint)FileAttributes.ReparsePoint) != 0 || (info.Attributes & (uint)FileAttributes.Directory) == 0) return RemoveResult.Changed;
        return IsAt(handle, path) ? MarkDeleted(handle) : RemoveResult.Changed;
    }

    /// <summary>Opens a file for backup under the same conditions as <see cref="RemoveFile"/>.</summary>
    public static FileStream? OpenForBackup(in FileEntry file, out RemoveResult problem)
    {
        var handle = CreateFile(Long(file.Path), GENERIC_READ, FILE_SHARE_READ, 0, OPEN_EXISTING, FILE_FLAG_OPEN_REPARSE_POINT, 0);
        if (handle.IsInvalid) { problem = Error(Marshal.GetLastPInvokeError()); handle.Dispose(); return null; }
        if (!GetFileInformationByHandle(handle, out var info)
            || (info.Attributes & (uint)(FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0
            || info.Size != file.Size || DateTime.FromFileTimeUtc(info.LastWriteTime).Ticks != file.LastWriteUtcTicks
            || !IsAt(handle, file.Path))
        {
            handle.Dispose();
            problem = RemoveResult.Changed;
            return null;
        }
        problem = RemoveResult.Removed;
        return new FileStream(handle, FileAccess.Read, 81920);
    }

    private static bool IsAt(SafeFileHandle handle, string path) => string.Equals(FinalPath(handle), path, StringComparison.OrdinalIgnoreCase);

    private static RemoveResult MarkDeleted(SafeFileHandle handle) =>
        SetFileInformationByHandle(handle, FileDispositionInfoEx, DISPOSITION_DELETE | DISPOSITION_POSIX | DISPOSITION_IGNORE_READONLY, sizeof(uint))
            ? RemoveResult.Removed : Error(Marshal.GetLastPInvokeError());

    private static RemoveResult Error(int code) => code switch
    {
        ERROR_FILE_NOT_FOUND or ERROR_PATH_NOT_FOUND => RemoveResult.AlreadyGone,
        ERROR_SHARING_VIOLATION or ERROR_LOCK_VIOLATION => RemoveResult.InUse,
        ERROR_ACCESS_DENIED => RemoveResult.Denied,
        ERROR_DIR_NOT_EMPTY => RemoveResult.NotEmpty,
        _ => RemoveResult.Failed,
    };

    public static string Describe(RemoveResult r) => r switch
    {
        RemoveResult.InUse => "in use",
        RemoveResult.Changed => "changed since the scan",
        RemoveResult.Denied => "access denied",
        RemoveResult.AlreadyGone => "already gone",
        RemoveResult.NotEmpty => "not empty",
        RemoveResult.Removed => "removed",
        _ => "could not be removed",
    };
}
