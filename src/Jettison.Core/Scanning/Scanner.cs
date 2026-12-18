using System.Collections.Concurrent;
using Jettison.Core.Model;
using Jettison.Core.Sys;

namespace Jettison.Core.Scanning;

public sealed record ScanProgress(string Activity, double Fraction, long BytesFound);

public sealed class ScanResult(DateTime finished, Dictionary<string, List<Finding>> findings, IReadOnlyList<string> problems)
{
    public DateTime Finished { get; } = finished;

    /// <summary>Parts of the scan that failed, for the log.</summary>
    public IReadOnlyList<string> Problems { get; } = problems;

    public IReadOnlyList<Finding> In(string categoryId) => findings.TryGetValue(categoryId, out var list) ? list : [];
    public IEnumerable<Finding> In(CleanArea area) => Scanner.Categories.Where(c => c.Area == area).SelectMany(c => In(c.Id));
    public IEnumerable<Finding> All => findings.Values.SelectMany(f => f);
    public IEnumerable<Finding> Selected => All.Where(f => f.Selected);

    public void Replace(Finding old, Finding rest)
    {
        foreach (var list in findings.Values)
            if (list.IndexOf(old) is >= 0 and var i) list[i] = rest;
    }

    public void Remove(IEnumerable<Finding> cleaned)
    {
        var set = cleaned.ToHashSet();
        foreach (var list in findings.Values) list.RemoveAll(set.Contains);
    }
}

/// <summary>Runs all scanners. Scanning only reads.</summary>
public sealed class Scanner(CleanContext context)
{
    public static Category RecycleBinCategory { get; } = new("windows.recyclebin", CleanArea.Files, "Windows", "Recycle Bin",
        "Everything you deleted before, on all drives. This cannot be undone or backed up.", Safety.Review) { Rebuildable = true, Glyph = "" };

    public static IReadOnlyList<Category> Categories { get; } = BuildCategories();

    public static Category Category(string id) => Categories.First(c => c.Id == id);

    private static List<Category> BuildCategories()
    {
        var files = FileRules.All.Select(r => r.Category).ToList();
        files.Insert(files.FindLastIndex(c => c.Group == "Windows") + 1, RecycleBinCategory);
        files.Insert(files.FindLastIndex(c => c.Group == LogScanner.Category.Group) + 1, LogScanner.Category);
        return [.. files, .. DockerScanner.Categories, .. LeftoverScanner.Categories, .. RegistryScanner.Categories];
    }

    public async Task<ScanResult> ScanAsync(IProgress<ScanProgress>? progress, CancellationToken ct)
    {
        var guard = new PathGuard(context);
        var targets = new TargetFinder(context);
        var findings = new ConcurrentDictionary<string, List<Finding>>();
        var problems = new ConcurrentQueue<string>();
        long bytes = 0;
        int done = 0;

        var work = new List<(string Name, Action Run)>();
        work.Add(("Leftovers of removed programs", () =>
        {
            var installed = InstalledPrograms.Collect(context, targets, ct);
            foreach (var (id, found) in new LeftoverScanner(context, guard).Scan(installed, targets, ct)) findings[id] = found;
        }));
        work.Add((LogScanner.Category.Name, () => Store(LogScanner.Category.Id, new LogScanner(context, guard).Scan(ct))));
        var files = new FileRuleScanner(context, guard);
        foreach (var rule in FileRules.All) work.Add((rule.Category.Name, () => Store(rule.Category.Id, files.Scan(rule, ct))));
        var registry = new RegistryScanner(context, targets);
        foreach (var category in RegistryScanner.Categories) work.Add((category.Name, () => Store(category.Id, registry.Scan(category.Id, ct))));
        if (context.Docker is not null || context.DockerDesktop is not null)
            work.Add(("Docker", () =>
            {
                foreach (var group in new DockerScanner(context).Scan(guard, ct).GroupBy(f => f.CategoryId)) Store(group.Key, [.. group]);
            }));
        if (!context.IsSandbox) work.Add((RecycleBinCategory.Name, () => Store(RecycleBinCategory.Id, RecycleBinFindings())));

        await Parallel.ForEachAsync(work, new ParallelOptions { MaxDegreeOfParallelism = 4, CancellationToken = ct }, async (item, _) =>
        {
            await Task.Yield();
            progress?.Report(new ScanProgress(item.Name, (double)Volatile.Read(ref done) / work.Count, Interlocked.Read(ref bytes)));
            try { item.Run(); }
            catch (Exception ex) when (ex is not OperationCanceledException) { problems.Enqueue($"{item.Name}: {ex.Message}"); }   // one failing part does not stop the rest
            progress?.Report(new ScanProgress(item.Name, (double)Interlocked.Increment(ref done) / work.Count, Interlocked.Read(ref bytes)));
        });

        var result = RemoveDuplicates(findings);
        Select(result);
        return new ScanResult(DateTime.Now, result, [.. problems]);

        void Store(string id, List<Finding> found)
        {
            findings[id] = found;
            Interlocked.Add(ref bytes, found.Sum(f => f.Size));
        }
    }

    private static List<Finding> RecycleBinFindings()
    {
        var (size, count) = RecycleBin.Query();
        return count == 0 ? [] :
        [
            new RecycleBinFinding { CategoryId = RecycleBinCategory.Id, Title = "Recycle Bin", Location = "All drives", TotalSize = size, ItemCount = count },
        ];
    }

    /// <summary>A file can match two rules (a log in an app's cache). It belongs to the first one, so sizes add up.</summary>
    private static Dictionary<string, List<Finding>> RemoveDuplicates(ConcurrentDictionary<string, List<Finding>> findings)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var result = new Dictionary<string, List<Finding>>();
        foreach (var category in Categories)
        {
            var list = new List<Finding>();
            foreach (var finding in findings.GetValueOrDefault(category.Id) ?? [])
            {
                if (category.Area != CleanArea.Files || finding is not FileFinding f) { list.Add(finding); continue; }
                var files = f.Files.Where(x => seen.Add(x.Path)).ToList();
                if (files.Count == f.Files.Count) list.Add(f);
                else if (files.Count > 0)
                    list.Add(new FileFinding
                    {
                        CategoryId = f.CategoryId, Title = f.Title, Location = f.Location, Reason = f.Reason, NeedsAdmin = f.NeedsAdmin,
                        Roots = f.Roots, Files = files, Directories = f.Directories, Processes = f.Processes,
                    });
            }
            result[category.Id] = [.. list.OrderByDescending(f => f.Size).ThenBy(f => f.Title, StringComparer.CurrentCultureIgnoreCase)];
        }
        return result;
    }

    private void Select(Dictionary<string, List<Finding>> findings)
    {
        foreach (var category in Categories)
        {
            bool on = context.Settings.Categories.TryGetValue(category.Id, out bool chosen) ? chosen : category.OnByDefault;
            // Found by a heuristic: the user picks these one by one, every time.
            if (category.Safety == Safety.Careful) on = false;
            foreach (var finding in findings[category.Id]) finding.Selected = on && CanClean(finding);
        }
    }

    public bool CanClean(Finding finding) => !finding.NeedsAdmin || context.IsElevated;
}
