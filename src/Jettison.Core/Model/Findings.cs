using Microsoft.Win32;

namespace Jettison.Core.Model;

public enum CleanArea { Files, Leftovers, Registry }

/// <summary>How sure we can be that removing something has no side effects.</summary>
public enum Safety
{
    /// <summary>Windows or the app makes it again, or it has no function any more.</summary>
    Safe,
    /// <summary>Normally fine, but worth a look first.</summary>
    Review,
    /// <summary>Found by a heuristic, or used by Windows itself: only for people who know what they remove.</summary>
    Careful,
}

/// <summary>A kind of clutter the app looks for. Shown as one card.</summary>
public sealed record Category(string Id, CleanArea Area, string Group, string Name, string Description, Safety Safety)
{
    /// <summary>Selected after a scan, unless the user decided otherwise.</summary>
    public bool OnByDefault { get; init; }

    /// <summary>Can only be read and removed with administrator rights.</summary>
    public bool NeedsAdmin { get; init; }

    /// <summary>Windows or the app makes or downloads it again: a backup has no value.</summary>
    public bool Rebuildable { get; init; }

    /// <summary>Segoe Fluent Icons glyph.</summary>
    public string Glyph { get; init; } = "";
}

/// <summary>A file as it was during the scan. It is only removed if it is still the same file.</summary>
public readonly record struct FileEntry(string Path, long Size, long LastWriteUtcTicks);

/// <summary>One thing that can be removed: the unit the user selects, and the unit of backup and restore.</summary>
public abstract class Finding
{
    public required string CategoryId { get; init; }
    public required string Title { get; init; }

    /// <summary>The folder, file or registry key, as shown to the user.</summary>
    public required string Location { get; init; }

    /// <summary>Why it was found.</summary>
    public string Reason { get; init; } = "";

    public bool NeedsAdmin { get; init; }
    public bool Selected { get; set; }

    /// <summary>What the last cleanup could not remove, and why. Null if nothing was tried yet.</summary>
    public string? Kept { get; set; }
    public virtual long Size => 0;
    public virtual int Count => 1;
}

public sealed class FileFinding : Finding
{
    /// <summary>Everything that is removed lies in (or is) one of these.</summary>
    public required IReadOnlyList<string> Roots { get; init; }
    public required IReadOnlyList<FileEntry> Files { get; init; }

    /// <summary>Folders to remove afterwards if they are empty, deepest first.</summary>
    public IReadOnlyList<string> Directories { get; init; } = [];

    /// <summary>Do nothing while one of these programs runs (process names without .exe).</summary>
    public IReadOnlyList<string> Processes { get; init; } = [];

    public override long Size => _size ??= Files.Sum(f => f.Size);
    public override int Count => Files.Count;
    private long? _size;
}

public sealed class RegistryFinding : Finding
{
    public required RegistryHive Hive { get; init; }
    public required string SubKey { get; init; }

    /// <summary>The value to remove; null removes the whole key.</summary>
    public string? ValueName { get; init; }

    /// <summary>The file or folder that no longer exists. Checked again right before removal.</summary>
    public required string MissingPath { get; init; }
}

public sealed class RecycleBinFinding : Finding
{
    public required long TotalSize { get; init; }
    public required int ItemCount { get; init; }
    public override long Size => TotalSize;
    public override int Count => ItemCount;
}

public enum DockerKind { Container, Image, Volume, BuildCache, Disk }

public sealed class DockerFinding : Finding
{
    public required DockerKind Kind { get; init; }

    /// <summary>What Docker calls it: an id, or the name of a volume. For the disk: the path of its file.</summary>
    public required string Id { get; init; }
    public required long TotalSize { get; init; }

    /// <summary>The names of an image.</summary>
    public IReadOnlyList<string> Tags { get; init; } = [];

    /// <summary>When a volume was made, to recognize a new one with the same name.</summary>
    public string? Created { get; init; }

    /// <summary>How large the disk file is now. How much of that is free is only known after making it smaller.</summary>
    public long FileSize { get; init; }

    /// <summary>For the disk: how many containers stop when Docker Desktop stops.</summary>
    public int RunningContainers { get; init; }
    public override long Size => TotalSize;
}
