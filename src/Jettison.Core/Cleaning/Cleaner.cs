using System.Diagnostics;
using System.Text;
using Jettison.Core.Config;
using Jettison.Core.Model;
using Jettison.Core.Scanning;
using Jettison.Core.Sys;

namespace Jettison.Core.Cleaning;

public sealed record CleanProgress(string Activity, double Fraction, long BytesFreed);

public sealed class CleanReport
{
    public DateTime Started { get; init; }
    public DateTime Finished { get; set; }
    public int Removed { get; set; }
    public int Skipped { get; set; }
    public long BytesFreed { get; set; }
    public bool Cancelled { get; set; }
    public string? LogFile { get; set; }
    public string? BackupFolder { get; set; }

    /// <summary>How much smaller Docker's disk file became; null if that was not asked or did not work.</summary>
    public long? DockerDiskFreed { get; set; }

    /// <summary>The free space in Docker's disk file is marked: it gets smaller when it is cleaned after the user quits Docker Desktop.</summary>
    public bool DockerDiskMarked { get; set; }

    /// <summary>Why Docker's disk file did not get smaller.</summary>
    public string? DockerDiskProblem { get; set; }

    /// <summary>Findings that are completely dealt with. The others are still there (partly).</summary>
    public List<Finding> Done { get; } = [];

    /// <summary>For findings that were partly cleaned: what is left of them.</summary>
    public Dictionary<Finding, Finding> Left { get; } = [];
}

/// <summary>
/// Removes the selected findings. For each one: check that it is allowed and still the same, back it up, and only then
/// remove it. What cannot be backed up is not removed.
/// </summary>
public sealed class Cleaner(CleanContext context, BackupStore backups, AppData data)
{
    /// <summary>Whether this finding will be backed up with the current settings.</summary>
    public bool BacksUp(Finding finding) => finding switch
    {
        RecycleBinFinding or DockerFinding => false,
        RegistryFinding => context.Settings.BackupRegistry,
        _ => context.Settings.FileBackup switch
        {
            FileBackupMode.Everything => true,
            FileBackupMode.Nothing => false,
            _ => !Scanner.Category(finding.CategoryId).Rebuildable,
        },
    };

    /// <summary>The running programs that keep some of these findings from being cleaned.</summary>
    public static List<string> RunningPrograms(IEnumerable<Finding> findings)
    {
        var running = RunningProcesses();
        return [.. findings.OfType<FileFinding>().SelectMany(f => f.Processes).Where(running.Contains).Distinct(StringComparer.OrdinalIgnoreCase)];
    }

    private static HashSet<string> RunningProcesses()
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in Process.GetProcesses()) using (p) names.Add(p.ProcessName);
        return names;
    }

    public Task<CleanReport> CleanAsync(IReadOnlyList<Finding> findings, IProgress<CleanProgress>? progress, CancellationToken ct) =>
        Task.Run(() => Clean(findings, progress, ct), CancellationToken.None);

    private CleanReport Clean(IReadOnlyList<Finding> findings, IProgress<CleanProgress>? progress, CancellationToken ct)
    {
        var report = new CleanReport { Started = DateTime.Now };
        var guard = new PathGuard(context);
        var targets = new TargetFinder(context);
        var running = RunningProcesses();

        Directory.CreateDirectory(data.LogsFolder);
        report.LogFile = Path.Combine(data.LogsFolder, $"{report.Started:yyyyMMdd-HHmmss}.log");
        using var log = new StreamWriter(report.LogFile, append: true, Encoding.UTF8);
        log.WriteLine($"{report.Started:yyyy-MM-dd HH:mm:ss}  Cleanup of {findings.Count} item(s){(context.IsElevated ? " as administrator" : "")}");

        BackupWriter? backup = null;
        long total = Math.Max(1, findings.Sum(f => f.Size) + findings.Count * 4096L), handled = 0;
        var clock = Stopwatch.StartNew();
        long lastReport = -1000;

        void Progress(string activity, long step)
        {
            handled += step;
            if (clock.ElapsedMilliseconds - lastReport < 100) return;
            lastReport = clock.ElapsedMilliseconds;
            progress?.Report(new CleanProgress(activity, Math.Min(1, (double)handled / total), report.BytesFreed));
        }

        long freedInDocker = 0;   // free again inside Docker's disk file, but not yet on the disk of this PC
        var reasons = new Dictionary<string, int>();   // of the finding that is being cleaned

        void Skip(string what, string why)
        {
            report.Skipped++;
            reasons[why] = reasons.GetValueOrDefault(why) + 1;
            log.WriteLine($"  kept     {what}  ({why})");
        }

        try
        {
            foreach (var finding in findings.OrderBy(f => f is DockerFinding { Kind: DockerKind.Disk }))   // last: the others make room in it
            {
                ct.ThrowIfCancellationRequested();
                reasons.Clear();
                Progress(finding.Title, 4096);
                log.WriteLine($"{Scanner.Category(finding.CategoryId).Name}: {finding.Title}  [{finding.Location}]");
                try
                {
                    if (finding.NeedsAdmin && !context.IsElevated) { Skip(finding.Location, "needs administrator rights"); continue; }
                    bool done = finding switch
                    {
                        FileFinding f => CleanFiles(f),
                        RegistryFinding r => CleanRegistry(r),
                        RecycleBinFinding b => CleanRecycleBin(b),
                        DockerFinding d => CleanDocker(d),
                        _ => false,
                    };
                    if (done) report.Done.Add(finding);
                }
                // Mostly: no room for the backup, or no access. This item stays; go on with the next.
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or System.Security.SecurityException)
                {
                    Skip(finding.Location, ex.Message);
                    if (finding is DockerFinding { Kind: DockerKind.Disk }) report.DockerDiskProblem = ex.Message.TrimEnd('.');
                }
                finally
                {
                    // Also when cancelled halfway: the screen must not count files that are gone.
                    if (finding is FileFinding f && !report.Done.Contains(f)) KeepRest(f);
                }
            }
            if (freedInDocker > 0 && !report.DockerDiskMarked && report.DockerDiskProblem is null && context.DockerDesktop is { } docker && docker.IsRunning())
                MarkDocker(docker);
        }
        catch (OperationCanceledException)
        {
            report.Cancelled = true;
            log.WriteLine("Cancelled.");
        }

        backup?.Finish();
        if (backup is { Manifest.Items.Count: > 0 }) report.BackupFolder = backup.Folder;
        report.Finished = DateTime.Now;
        log.WriteLine($"{report.Finished:yyyy-MM-dd HH:mm:ss}  Removed {report.Removed}, kept {report.Skipped}, freed {Format.Bytes(report.BytesFreed)}");
        if (report.BackupFolder is not null) log.WriteLine($"Backup: {report.BackupFolder}");
        data.AddHistory(new RunRecord(report.Started, report.Finished, "clean", report.Removed, report.Skipped, report.BytesFreed, report.Cancelled, report.LogFile));
        return report;

        void KeepRest(FileFinding f)
        {
            var rest = f.Files.Where(x => File.Exists(x.Path)).ToList();
            if (rest.Count == 0 && f.Files.Count > 0) { report.Done.Add(f); return; }
            if (rest.Count == f.Files.Count && reasons.Count == 0) return;   // not touched
            report.Left[f] = new FileFinding
            {
                CategoryId = f.CategoryId, Title = f.Title, Location = f.Location, Reason = f.Reason, NeedsAdmin = f.NeedsAdmin,
                Roots = f.Roots, Files = rest, Directories = f.Directories, Processes = f.Processes,
                Kept = reasons.Count == 0 ? null : "Kept by the last cleanup: " + string.Join(", ", reasons.Select(r => $"{r.Value:N0} {r.Key}")) + ".",
            };
        }

        bool CleanFiles(FileFinding f)
        {
            if (f.Processes.FirstOrDefault(running.Contains) is { } process) { Skip(f.Location, $"{process} is running"); Progress(f.Title, f.Size); return false; }

            bool complete = true;
            var files = new List<FileEntry>();
            foreach (var file in f.Files)
                if (guard.Refuse(file.Path, f.Roots) is { } reason) { Skip(file.Path, reason); complete = false; }
                else files.Add(file);
            var directories = f.Directories.Where(d => guard.Refuse(d, f.Roots) is null).ToList();

            bool backsUp = BacksUp(f);
            if (backsUp)
            {
                backup ??= backups.Create(report.Started);
                if (!context.IsSandbox) CheckFreeSpace(backup.Folder, files.Sum(x => x.Size));   // a made-up PC is not about this disk
                total += f.Size;   // reading for the backup counts as work too
                files = backup.AddFiles(f, files, directories, (file, result) =>
                {
                    if (result == RemoveResult.AlreadyGone) return;
                    Skip(file.Path, FileSystem.Describe(result));
                    complete = false;
                }, file => Progress(f.Title, file.Size), ct);
            }

            foreach (var file in files)
            {
                // After a backup, finish this finding: otherwise files would be both in the backup and still there.
                if (!backsUp) ct.ThrowIfCancellationRequested();
                var result = FileSystem.RemoveFile(file);
                if (result == RemoveResult.Removed)
                {
                    report.Removed++;
                    report.BytesFreed += file.Size;
                    log.WriteLine($"  removed  {file.Path}");
                }
                else if (result != RemoveResult.AlreadyGone) { Skip(file.Path, FileSystem.Describe(result)); complete = false; }
                Progress(f.Title, file.Size);
            }
            // Not counted or reported: a folder that got new files in the meantime simply stays.
            bool emptied = false;
            foreach (string folder in directories)
                if (FileSystem.RemoveEmptyFolder(folder) == RemoveResult.Removed) { emptied = true; log.WriteLine($"  removed  {folder}\\"); }
            if (f.Files.Count == 0) { if (emptied) report.Removed++; else complete = false; }
            return complete;
        }

        bool CleanRegistry(RegistryFinding r)
        {
            if (!RegistryScanner.MayRemove(r)) { Skip(r.Location, "not a place that may be cleaned"); return false; }
            if (targets.MissingPath(r.MissingPath) is null) { Skip(r.Location, $"{r.MissingPath} exists again"); return true; }

            int split = r.SubKey.LastIndexOf('\\');
            string parentPath = r.ValueName is null ? r.SubKey[..split] : r.SubKey;
            using var parent = context.OpenKey(r.Hive, parentPath, writable: true);
            if (parent is null) { Skip(r.Location, "access denied"); return false; }

            if (r.ValueName is null)
            {
                string name = r.SubKey[(split + 1)..];
                using (var key = parent.OpenSubKey(name))
                {
                    if (key is null) return true;   // already gone
                    if (BacksUp(r)) (backup ??= backups.Create(report.Started)).AddRegistry(r, RegFile.Export(key));
                }
                parent.DeleteSubKeyTree(name, throwOnMissingSubKey: false);
            }
            else
            {
                if (!parent.GetValueNames().Contains(r.ValueName, StringComparer.OrdinalIgnoreCase)) return true;
                if (BacksUp(r)) (backup ??= backups.Create(report.Started)).AddRegistry(r, RegFile.Export(parent, r.ValueName));
                parent.DeleteValue(r.ValueName, throwOnMissingValue: false);
            }
            report.Removed++;
            log.WriteLine($"  removed  {r.Location}");
            return true;
        }

        bool CleanRecycleBin(RecycleBinFinding b)
        {
            if (context.IsSandbox || !RecycleBin.Empty()) { Skip(b.Location, "could not be emptied"); return false; }
            long freed = Math.Max(0, b.TotalSize - RecycleBin.Query().Size);
            report.Removed += b.ItemCount;
            report.BytesFreed += freed;
            log.WriteLine($"  emptied  {b.ItemCount} item(s)");
            Progress(b.Title, b.Size);
            return true;
        }

        void MarkDocker(DockerDesktop desktop)
        {
            progress?.Report(new CleanProgress("Marking the free space in the disk file of Docker", Math.Min(1, (double)handled / total), report.BytesFreed));
            report.DockerDiskProblem = desktop.MarkFree(ct);
            report.DockerDiskMarked = report.DockerDiskProblem is null;
            log.WriteLine(report.DockerDiskProblem is { } problem ? $"  Docker disk file: {problem}" : "  Docker disk file: free space marked");
        }

        bool CleanDocker(DockerFinding d)
        {
            if (d.Kind == DockerKind.Disk && context.DockerDesktop is { } desktop && desktop.IsRunning())
            {
                MarkDocker(desktop);
                Skip(d.Title, "Docker Desktop is running");
                return false;
            }
            if (d.Kind == DockerKind.Disk)
                progress?.Report(new CleanProgress("Making the disk file of Docker smaller. This can take some minutes.", Math.Min(1, (double)handled / total), report.BytesFreed));
            var (freed, why) = new DockerScanner(context).Remove(d, ct);
            if (freed is null)
            {
                Skip(d.Title, why);
                if (d.Kind == DockerKind.Disk) report.DockerDiskProblem = why;
                return false;
            }
            if (d.Kind == DockerKind.Disk)
            {
                // What was removed inside is part of this: count it once, and as what Windows really got back.
                report.BytesFreed += freed.Value - freedInDocker;
                freedInDocker = 0;
                log.WriteLine($"  shrunk   {d.Location}  ({Format.Bytes(freed.Value)} smaller)");
                report.DockerDiskFreed = freed;
                return true;
            }
            freedInDocker += freed.Value;
            report.Removed++;
            report.BytesFreed += freed.Value;
            log.WriteLine($"  removed  {d.Title}");
            Progress(d.Title, d.Size);
            return true;
        }
    }

    private static void CheckFreeSpace(string folder, long needed)
    {
        var drive = new DriveInfo(Path.GetPathRoot(Path.GetFullPath(folder))!);
        // Room for everything uncompressed, and leave Windows some space to work with.
        if (drive.AvailableFreeSpace < needed + 50L * 1024 * 1024)
            throw new IOException($"not enough space on {drive.Name} for a backup of {Format.Bytes(needed)}");
    }
}
