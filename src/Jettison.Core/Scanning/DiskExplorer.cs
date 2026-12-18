using System.Buffers;
using System.Security.Cryptography;
using Jettison.Core.Model;
using Jettison.Core.Sys;
using static Jettison.Core.Sys.Native;

namespace Jettison.Core.Scanning;

/// <summary>A file of the user, as it was during the scan. <paramref name="Protected"/>: why Jettison does not move it, or null.</summary>
public sealed record DiskFile(string Path, long Size, long LastWriteUtcTicks, string? Protected = null)
{
    public string Name => System.IO.Path.GetFileName(Path);
    public string Folder => System.IO.Path.GetDirectoryName(Path) ?? "";
    public DateTime Changed => new DateTime(LastWriteUtcTicks, DateTimeKind.Utc).ToLocalTime();
    internal FileEntry Entry => new(Path, Size, LastWriteUtcTicks);
}

/// <summary>A folder with the size of everything below it.</summary>
public sealed class FolderUsage(string name, FolderUsage? parent)
{
    private List<FolderUsage>? _folders;

    /// <summary>The name; of the top folder the full path.</summary>
    public string Name { get; } = name;
    public FolderUsage? Parent { get; } = parent;
    public string Path => Parent is null ? Name : System.IO.Path.Combine(Parent.Path, Name);
    public IReadOnlyList<FolderUsage> Folders => _folders ?? [];
    public long Size { get; internal set; }
    public int Files { get; internal set; }

    /// <summary>The files directly in this folder.</summary>
    public long OwnSize { get; internal set; }
    public int OwnFiles { get; internal set; }

    internal void Add(FolderUsage folder) => (_folders ??= []).Add(folder);
}

public sealed class DiskUsage(FolderUsage root, List<DiskFile> files)
{
    public FolderUsage Root { get; } = root;

    /// <summary>The largest files, largest first.</summary>
    public IReadOnlyList<DiskFile> Files => files;

    /// <summary>Takes files that are gone out of the list and the folder sizes.</summary>
    public void Remove(IReadOnlyCollection<DiskFile> gone)
    {
        foreach (var file in gone)
        {
            if (!files.Remove(file)) continue;
            var folder = Root;
            foreach (string name in Path.GetRelativePath(Root.Path, file.Folder).Split('\\').Where(n => n != "."))
            {
                Subtract(folder);
                if (folder.Folders.FirstOrDefault(f => f.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) is not { } next) break;
                folder = next;
            }
            Subtract(folder);
            folder.OwnSize -= file.Size;
            folder.OwnFiles--;

            void Subtract(FolderUsage f) { f.Size -= file.Size; f.Files--; }
        }
    }
}

/// <summary>Files with exactly the same contents.</summary>
public sealed record DuplicateGroup(long Size, IReadOnlyList<DiskFile> Files)
{
    /// <summary>What becomes free when one copy stays.</summary>
    public long Extra => Size * (Files.Count - 1);
}

/// <summary>Shows where the space went: the largest files and folders, and files that exist more than once. Only reads.</summary>
public sealed class DiskExplorer(CleanContext context)
{
    public const int MostFiles = 500;

    /// <summary>Smaller duplicates are many, and free little.</summary>
    public const long SmallestDuplicate = 1024 * 1024;
    private const int Sample = 64 * 1024;

    // Files that are only online (OneDrive): they take no space, and reading them would download them.
    private const FileAttributes Online = FileAttributes.Offline | (FileAttributes)0x40000 | (FileAttributes)0x400000;

    private readonly PathGuard _guard = new(context);

    /// <param name="progress">The fraction is -1 while it is not known.</param>
    public DiskUsage FindLarge(string folder, IProgress<ScanProgress>? progress, CancellationToken ct)
    {
        string top = Real(folder);
        double expected = Path.GetPathRoot(top) == top && new DriveInfo(top) is var drive ? drive.TotalSize - drive.TotalFreeSpace : 0;
        var root = new FolderUsage(top, null);
        var all = new List<FolderUsage> { root };
        var largest = new PriorityQueue<DiskFile, long>();
        var pending = new Stack<(FolderUsage Folder, string Path)>();
        pending.Push((root, top));
        var report = new Throttle(progress);
        long bytes = 0;

        while (pending.TryPop(out var current))
        {
            ct.ThrowIfCancellationRequested();
            report.Say(current.Path, expected > 0 ? Math.Min(1, bytes / expected) : -1, bytes);
            foreach (var item in FileSystem.Children(current.Path))
            {
                if (FileSystem.IsLink(item)) continue;
                if (item is DirectoryInfo)
                {
                    var child = new FolderUsage(item.Name, current.Folder);
                    current.Folder.Add(child);
                    all.Add(child);
                    pending.Push((child, item.FullName));
                }
                else if (item is FileInfo file && (file.Attributes & Online) == 0)
                {
                    long size = SizeOnDisk(file);
                    current.Folder.OwnSize += size;
                    current.Folder.OwnFiles++;
                    bytes += size;
                    if (size == 0 || (largest.Count == MostFiles && largest.TryPeek(out _, out long smallest) && size <= smallest)) continue;
                    largest.Enqueue(new DiskFile(file.FullName, size, file.LastWriteTimeUtc.Ticks), size);
                    if (largest.Count > MostFiles) largest.Dequeue();
                }
            }
        }

        // Every folder comes after its parent, so backwards each one is complete when it is added.
        for (int i = all.Count - 1; i >= 0; i--)
        {
            var f = all[i];
            f.Size += f.OwnSize;
            f.Files += f.OwnFiles;
            if (f.Parent is null) continue;
            f.Parent.Size += f.Size;
            f.Parent.Files += f.Files;
        }
        return new DiskUsage(root, [.. largest.UnorderedItems.Select(x => x.Element with { Protected = _guard.RefuseMove(x.Element.Path) }).OrderByDescending(f => f.Size)]);
    }

    /// <summary>
    /// Compares by size, then by a sample, and then by everything. Skips what belongs to Windows and programs: they need their own copy.
    /// </summary>
    public List<DuplicateGroup> FindDuplicates(string folder, IProgress<ScanProgress>? progress, CancellationToken ct)
    {
        string top = Real(folder);
        var report = new Throttle(progress);
        var bySize = new Dictionary<long, List<DiskFile>>();
        long seen = 0;

        bool Enter(DirectoryInfo d) => (d.Attributes & (FileAttributes.Hidden | FileAttributes.System)) == 0
            && !d.Name.Equals("node_modules", StringComparison.OrdinalIgnoreCase) && _guard.RefuseMove(d.FullName) is null;

        foreach (var item in _guard.RefuseMove(top) is null || Path.GetPathRoot(top) == top ? FileSystem.Walk(top, Enter, ct) : [])
        {
            if (item is not FileInfo file || FileSystem.IsLink(file)) continue;
            report.Say(file.DirectoryName ?? top, -1, seen);
            if ((file.Attributes & (Online | FileAttributes.Hidden | FileAttributes.System)) != 0 || file.Length < SmallestDuplicate) continue;
            if (_guard.RefuseMove(file.FullName) is not null) continue;
            seen += file.Length;
            if (!bySize.TryGetValue(file.Length, out var same)) bySize[file.Length] = same = [];
            same.Add(new DiskFile(file.FullName, file.Length, file.LastWriteTimeUtc.Ticks));
        }

        var candidates = bySize.Values.Where(g => g.Count > 1).ToList();
        double total = Math.Max(1, candidates.Sum(g => (double)g[0].Size * g.Count));
        double handled = 0;
        long extra = 0;
        var found = new List<DuplicateGroup>();
        foreach (var files in candidates)
        {
            double before = handled;
            // Two names for one file (hard links) are not two copies: removing one frees nothing.
            var identities = new HashSet<(uint, uint, uint)>();
            var alike = Split(files, f => Hash(f, sampleOnly: true, identities, null, ct));
            foreach (var group in alike)
            {
                // The sample is the whole file when it is small.
                var equal = group[0].Size <= 2 * Sample ? [group] : Split(group, f => Hash(f, sampleOnly: false, null, n =>
                {
                    handled += n;
                    report.Say(f.Path, Math.Min(1, handled / total), extra);
                }, ct));
                foreach (var copies in equal)
                {
                    var result = new DuplicateGroup(copies[0].Size, [.. copies.OrderBy(f => f.LastWriteUtcTicks).ThenBy(f => f.Path, StringComparer.CurrentCultureIgnoreCase)]);
                    found.Add(result);
                    extra += result.Extra;
                }
            }
            handled = before + (double)files[0].Size * files.Count;
            report.Say(files[0].Path, Math.Min(1, handled / total), extra);
        }
        return [.. found.OrderByDescending(g => g.Extra)];
    }

    private static List<List<DiskFile>> Split(List<DiskFile> files, Func<DiskFile, string?> key) =>
        [.. files.Select(f => (File: f, Key: key(f))).Where(x => x.Key is not null).GroupBy(x => x.Key).Where(g => g.Count() > 1).Select(g => g.Select(x => x.File).ToList())];

    /// <summary>Null if the file cannot be read, changed, or was already seen under another name.</summary>
    private static string? Hash(DiskFile file, bool sampleOnly, HashSet<(uint, uint, uint)>? identities, Action<int>? read, CancellationToken ct)
    {
        byte[] buffer = ArrayPool<byte>.Shared.Rent(1024 * 1024);
        try
        {
            using var stream = FileSystem.OpenForBackup(file.Entry, out _);   // only reads, and only if it is still the same file
            if (stream is null) return null;
            if (identities is not null)
            {
                if (!GetFileInformationByHandle(stream.SafeFileHandle, out var info)) return null;
                if (info.NumberOfLinks > 1 && !identities.Add((info.VolumeSerialNumber, info.IndexHigh, info.IndexLow))) return null;
            }
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            if (sampleOnly && file.Size > 2 * Sample)
            {
                stream.ReadExactly(buffer, 0, Sample);
                stream.Seek(-Sample, SeekOrigin.End);
                stream.ReadExactly(buffer, Sample, Sample);
                hash.AppendData(buffer, 0, 2 * Sample);
            }
            else
                for (int n; (n = stream.Read(buffer)) > 0; read?.Invoke(n))
                {
                    ct.ThrowIfCancellationRequested();
                    hash.AppendData(buffer, 0, n);
                }
            ct.ThrowIfCancellationRequested();
            return Convert.ToHexString(hash.GetHashAndReset());
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
        finally { ArrayPool<byte>.Shared.Return(buffer); }
    }

    private static string Real(string folder) =>
        FileSystem.Resolve(Path.GetFullPath(folder)) ?? throw new IOException($"{folder} cannot be opened, or is not on a disk of this PC.");

    /// <summary>Virtual disks and compressed files can take much less space than their length.</summary>
    private long SizeOnDisk(FileInfo file)
    {
        if (context.IsSandbox || (file.Attributes & (FileAttributes.SparseFile | FileAttributes.Compressed)) == 0) return file.Length;
        uint low = GetCompressedFileSize(@"\\?\" + file.FullName, out uint high);
        return low == uint.MaxValue && System.Runtime.InteropServices.Marshal.GetLastPInvokeError() != 0 ? file.Length : ((long)high << 32) | low;
    }

    private sealed class Throttle(IProgress<ScanProgress>? progress)
    {
        private long _last = -1000;

        public void Say(string activity, double fraction, long bytes)
        {
            if (progress is null || Environment.TickCount64 - _last < 100) return;
            _last = Environment.TickCount64;
            progress.Report(new ScanProgress(activity, fraction, bytes));
        }
    }
}
