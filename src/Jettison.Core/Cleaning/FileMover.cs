using System.Runtime.ExceptionServices;
using System.Text;
using Jettison.Core.Config;
using Jettison.Core.Model;
using Jettison.Core.Scanning;
using Jettison.Core.Sys;

namespace Jettison.Core.Cleaning;

public sealed record MoveReport(IReadOnlyList<DiskFile> Moved, int Kept, bool Cancelled, string LogFile)
{
    public long Size => Moved.Sum(f => f.Size);
}

/// <summary>
/// Moves files that the user picked one by one to the Recycle Bin. These can be personal files, so they are never deleted directly.
/// </summary>
/// <param name="recycle">Moves one file and tells whether that worked. A sandbox simply deletes it.</param>
public sealed class FileMover(CleanContext context, AppData data, Func<string, bool>? recycle = null)
{
    /// <summary>Activity of this kind in the history. The space is only free after emptying the Recycle Bin.</summary>
    public const string Kind = "recycle";

    /// <param name="groups">For duplicates: of each group at least one copy that is still the same must stay.</param>
    /// <param name="window">The window for a question of Windows, when a file does not fit in the Recycle Bin.</param>
    public Task<MoveReport> MoveAsync(IReadOnlyList<DiskFile> files, IReadOnlyList<DuplicateGroup>? groups, nint window, IProgress<CleanProgress>? progress, CancellationToken ct)
    {
        // The shell wants a thread of its own kind (STA).
        var done = new TaskCompletionSource<MoveReport>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try { done.SetResult(Move(files, groups, window, progress, ct)); }
            catch (Exception ex) { done.SetException(ExceptionDispatchInfo.SetCurrentStackTrace(ex)); }
        }) { IsBackground = true, Name = "Recycle Bin" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return done.Task;
    }

    private MoveReport Move(IReadOnlyList<DiskFile> files, IReadOnlyList<DuplicateGroup>? groups, nint window, IProgress<CleanProgress>? progress, CancellationToken ct)
    {
        var started = DateTime.Now;
        var guard = new PathGuard(context);
        var move = recycle ?? (context.IsSandbox ? Delete : path => RecycleBin.Move(path, window));
        var moved = new List<DiskFile>();
        var chosen = files.ToHashSet();
        var groupOf = (groups ?? []).SelectMany(g => g.Files.Select(f => (File: f, Group: g))).ToDictionary(x => x.File, x => x.Group);
        long size = 0;
        int kept = 0;
        bool cancelled = false;

        Directory.CreateDirectory(data.LogsFolder);
        string logFile = Path.Combine(data.LogsFolder, $"{started:yyyyMMdd-HHmmss}-recycle.log");
        using (var log = new StreamWriter(logFile, append: true, Encoding.UTF8))
        {
            log.WriteLine($"{started:yyyy-MM-dd HH:mm:ss}  {Format.Count(files.Count, "file")} to the Recycle Bin");
            for (int i = 0; i < files.Count; i++)
            {
                if (cancelled = ct.IsCancellationRequested) { log.WriteLine("Cancelled."); break; }
                var file = files[i];
                progress?.Report(new CleanProgress(file.Path, (double)i / files.Count, size));
                string? problem = guard.RefuseMove(file.Path) ?? Changed(file) ?? (groups is null ? null : NoCopy(file));
                if (problem is null && !move(file.Path)) problem = "in use, no access, or it does not fit in the Recycle Bin";
                if (problem is not null)
                {
                    kept++;
                    log.WriteLine($"  kept     {file.Path}  ({problem})");
                    continue;
                }
                moved.Add(file);
                size += file.Size;
                log.WriteLine($"  moved    {file.Path}");
            }
        }
        data.AddHistory(new RunRecord(started, DateTime.Now, Kind, moved.Count, kept, size, cancelled, logFile));
        return new MoveReport(moved, kept, cancelled, logFile);

        static string? Changed(DiskFile file) => FileSystem.CheckSame(file.Path, file.LastWriteUtcTicks) is var r && r == RemoveResult.Removed ? null : FileSystem.Describe(r);

        string? NoCopy(DiskFile file) =>
            groupOf.TryGetValue(file, out var group) && group.Files.Any(f => !chosen.Contains(f) && Changed(f) is null)
                ? null : "no other copy of it would stay";
    }

    private static bool Delete(string path)
    {
        try { File.Delete(path); return true; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }
}
