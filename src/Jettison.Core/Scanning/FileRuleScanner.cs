using System.IO.Enumeration;
using System.Text.RegularExpressions;
using Jettison.Core.Model;
using Jettison.Core.Sys;

namespace Jettison.Core.Scanning;

/// <summary>Turns a <see cref="FileRule"/> into findings: one per app, profile or folder.</summary>
public sealed class FileRuleScanner(CleanContext context, PathGuard guard)
{
    private sealed class Draft
    {
        public readonly List<string> Roots = [];
        public readonly Dictionary<string, FileEntry> Files = new(StringComparer.OrdinalIgnoreCase);
        public readonly List<string> Directories = [];
        public readonly HashSet<string> Processes = new(StringComparer.OrdinalIgnoreCase);
    }

    public List<Finding> Scan(FileRule rule, CancellationToken ct)
    {
        var category = rule.Category;
        if (category.NeedsAdmin && !context.IsElevated) return [];

        int days = rule.Age switch { MinimumAge.Temporary => context.Settings.TempDays, MinimumAge.Log => context.Settings.LogDays, _ => 0 };
        var cutoff = days == 0 ? DateTime.MaxValue : DateTime.UtcNow.AddDays(-days);
        var drafts = new Dictionary<string, Draft>(StringComparer.OrdinalIgnoreCase);

        foreach (var target in rule.Targets)
            foreach (var (path, match) in Expand(target.Path, target.SingleFile))
            {
                ct.ThrowIfCancellationRequested();
                // Two targets can overlap (a shared cache looks like a profile): the first one gets it.
                if (drafts.Values.Any(d => d.Roots.Any(r => PathGuard.IsInside(path, r)))) continue;
                string title = target.Title ?? match ?? path;
                if (!drafts.TryGetValue(title, out var draft)) drafts[title] = draft = new Draft();
                draft.Processes.UnionWith(target.Processes);
                if (rule.ProcessFromName && match is not null) draft.Processes.Add(match);

                if (target.SingleFile) AddFile(draft, path);
                else AddFolder(draft, path, target, cutoff, ct);
            }

        return drafts.Where(d => d.Value.Files.Count > 0).Select(Finding (d) => new FileFinding
        {
            CategoryId = category.Id,
            Title = ShortTitle(d.Key),
            Location = CommonFolder(d.Value.Roots),
            Roots = d.Value.Roots,
            Files = [.. d.Value.Files.Values],
            Directories = [.. d.Value.Directories.OrderByDescending(p => p.Length)],
            Processes = [.. d.Value.Processes],
            NeedsAdmin = category.NeedsAdmin,
        }).ToList();
    }

    private void AddFile(Draft draft, string path)
    {
        var file = new FileInfo(path);
        if (!file.Exists || FileSystem.IsLink(file) || FileSystem.Resolve(file.DirectoryName!) is not { } folder) return;
        string real = Path.Combine(folder, file.Name);
        if (guard.Refuse(real, [real]) is not null) return;
        draft.Roots.Add(real);
        draft.Files[real] = new FileEntry(real, file.Length, file.LastWriteTimeUtc.Ticks);
    }

    private void AddFolder(Draft draft, string path, Target target, DateTime cutoff, CancellationToken ct)
    {
        if (FileSystem.Resolve(path) is not { } root) return;
        var items = target.Recurse ? FileSystem.Walk(root, d => !guard.IsExcluded(d.FullName), ct) : FileSystem.Children(root);
        string[] roots = [root];
        bool any = false;
        foreach (var item in items)
        {
            if (FileSystem.IsLink(item)) continue;
            // Unpacked files keep the date they had in the archive, so also look at when they appeared on this PC.
            if (cutoff != DateTime.MaxValue && (item.LastWriteTimeUtc > cutoff || item.CreationTimeUtc > cutoff)) continue;
            if (item is DirectoryInfo)
            {
                if (target.Files == "*" && guard.Refuse(item.FullName, roots) is null) draft.Directories.Add(item.FullName);
            }
            else if (item is FileInfo file && Matches(file.Name, target.Files) && guard.Refuse(file.FullName, roots) is null)
            {
                try { draft.Files[file.FullName] = FileSystem.Entry(file); any = true; }
                catch (IOException) { }   // removed in the meantime
            }
        }
        if (any && !draft.Roots.Contains(root, StringComparer.OrdinalIgnoreCase)) draft.Roots.Add(root);
    }

    private static bool Matches(string name, string pattern) => pattern == "*" || FileSystemName.MatchesSimpleExpression(pattern, name);

    /// <summary>The existing folders (or files) for a path with *, and the name that the first * stood for.</summary>
    private List<(string Path, string? Match)> Expand(string pattern, bool file)
    {
        string full = context.Expand(pattern);
        if (full.Contains('%') || full.Length < 4 || full[1] != ':') return [];
        string[] parts = full.Split('\\');
        IEnumerable<(string Path, string? Match)> found = [(parts[0] + "\\", null)];
        foreach (string part in parts.Skip(1))
        {
            if (part.Length == 0) continue;
            found = part.Contains('*')
                ? found.SelectMany(f => FileSystem.Folders(f.Path).Where(d => Matches(d.Name, part)).Select(d => (d.FullName, f.Match ?? (string?)d.Name)))
                : found.Select(f => (Path.Combine(f.Path, part), f.Match));
        }
        return found.Where(f => file ? File.Exists(f.Path) : Directory.Exists(f.Path)).ToList();
    }

    private static string CommonFolder(List<string> roots)
    {
        string common = roots[0];
        while (common.Length > 3 && !roots.All(r => PathGuard.IsInsideOrSame(r, common))) common = Path.GetDirectoryName(common) ?? "";
        return common;
    }

    private static string ShortTitle(string title)
    {
        if (title.Length > 3 && title[1] == ':') return Path.GetFileName(title);
        return title.EndsWith("-updater", StringComparison.OrdinalIgnoreCase) ? title[..^8] : title;
    }
}

/// <summary>Finds old logs that apps keep in their own "logs" folders.</summary>
public sealed partial class LogScanner(CleanContext context, PathGuard guard)
{
    public static Category Category { get; } = new("logs.apps", CleanArea.Files, "Logs and reports", "Old app logs",
        "Log files in the “logs” folders of apps.", Safety.Safe) { OnByDefault = true, Glyph = "" };

    [GeneratedRegex(@"\.(log|etl|trace)(\.(\d+|old|bak|gz|zip))*$|\.log[._-][\w.-]*$|^[\w. -]*log[\w. -]*\.txt$", RegexOptions.IgnoreCase)]
    private static partial Regex LogName();

    /// <summary>
    /// Databases also call their files ".log": LevelDB (000003.log) and the Windows ESE engine (edb00012.log, V01.log).
    /// Those are data, not logs.
    /// </summary>
    [GeneratedRegex(@"^(\d+|edb\w*|[VJ]\d\w*|ib_logfile\d*)\.log$", RegexOptions.IgnoreCase)]
    private static partial Regex DatabaseLog();

    internal static bool IsLog(string name) => LogName().IsMatch(name) && !DatabaseLog().IsMatch(name);

    public List<Finding> Scan(CancellationToken ct)
    {
        var cutoff = DateTime.UtcNow.AddDays(-context.Settings.LogDays);
        var found = new List<Finding>();
        string? temp = FileSystem.Resolve(context["TEMP"]);

        foreach (string variable in (string[])["LOCALAPPDATA", "APPDATA", "PROGRAMDATA"])
        {
            if (FileSystem.Resolve(context[variable]) is not { } root) continue;
            string windowsData = Path.Combine(root, "Microsoft", "Windows");
            foreach (var folder in LogFolders(root, 0, windowsData))
            {
                var files = new List<FileEntry>();
                foreach (var item in FileSystem.Walk(folder.FullName, ct: ct))
                {
                    if (item is not FileInfo file || FileSystem.IsLink(file) || !IsLog(file.Name)) continue;
                    if (file.LastWriteTimeUtc > cutoff || file.CreationTimeUtc > cutoff) continue;
                    if (File.Exists(Path.Combine(file.DirectoryName!, "CURRENT"))) continue;   // a LevelDB or RocksDB folder
                    if (guard.Refuse(file.FullName, [folder.FullName]) is null) files.Add(FileSystem.Entry(file));
                }
                if (files.Count == 0) continue;
                found.Add(new FileFinding
                {
                    CategoryId = Category.Id, Title = AppName(Path.GetRelativePath(root, folder.FullName)), Location = folder.FullName,
                    Roots = [folder.FullName], Files = files, NeedsAdmin = variable == "PROGRAMDATA",   // services write these
                });
            }
        }
        return found;

        IEnumerable<DirectoryInfo> LogFolders(string folder, int depth, string skip)
        {
            ct.ThrowIfCancellationRequested();
            foreach (var child in FileSystem.Folders(folder))
            {
                if (guard.IsExcluded(child.FullName)) continue;
                if (child.Name.ToLowerInvariant() is "log" or "logs") yield return child;
                else if (depth < 6 && child.Name.ToLowerInvariant() is not ("node_modules" or ".git")
                         && !child.FullName.Equals(temp, StringComparison.OrdinalIgnoreCase)
                         && !child.FullName.Equals(skip, StringComparison.OrdinalIgnoreCase))
                    foreach (var nested in LogFolders(child.FullName, depth + 1, skip)) yield return nested;
            }
        }
    }

    /// <summary>"Vendor\App\logs" gives Vendor; for a Store app the name of its package.</summary>
    private static string AppName(string relative)
    {
        string[] parts = relative.Split('\\');
        return parts.Length > 2 && parts[0].ToLowerInvariant() is "packages" or "programs" ? parts[1].Split('_')[0]
            : parts.Length > 2 && parts[0].Equals("Microsoft", StringComparison.OrdinalIgnoreCase) ? "Microsoft " + parts[1]
            : parts[0];
    }
}
