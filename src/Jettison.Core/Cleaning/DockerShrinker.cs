using System.Text;
using Jettison.Core.Config;
using Jettison.Core.Model;
using Jettison.Core.Sys;

namespace Jettison.Core.Cleaning;

public enum ShrinkState { Waiting, Done, NothingToDo, Failed }

public sealed record ShrinkResult(ShrinkState State, long Freed = 0, string? Problem = null);

/// <summary>Gives the free space in Docker's disk file back to Windows, at a moment that Docker does not use the file.</summary>
public sealed class DockerShrinker(CleanContext context, AppData data)
{
    /// <summary>Activity of this kind in the history.</summary>
    public const string Kind = "docker";

    /// <summary>Less than this is not worth it: Docker always leaves a few loose blocks.</summary>
    public const long Smallest = 10L * 1024 * 1024;

    public ShrinkResult TryShrink()
    {
        if (context.DockerDesktop is not { } docker || docker.FindDisk(context) is not { } path) return new(ShrinkState.NothingToDo);
        if (!docker.IsFree(path)) return new(ShrinkState.Waiting);
        if (docker.Reclaimable(path) < Smallest) return new(ShrinkState.NothingToDo);

        var started = DateTime.Now;
        long before = new FileInfo(path).Length;
        string? problem = docker.Compact(path);
        if (problem is not null && !docker.IsFree(path)) return new(ShrinkState.Waiting);   // Docker was just faster
        long freed = Math.Max(0, before - new FileInfo(path).Length);

        Directory.CreateDirectory(data.LogsFolder);
        string log = Path.Combine(data.LogsFolder, $"{started:yyyyMMdd-HHmmss}-docker.log");
        File.WriteAllText(log, $"{started:yyyy-MM-dd HH:mm:ss}  Docker disk file {path}\r\n" + (problem is null
            ? $"  from {Format.Bytes(before)} to {Format.Bytes(before - freed)}, freed {Format.Bytes(freed)}\r\n" : $"  not made smaller: {problem}\r\n"), Encoding.UTF8);
        data.AddHistory(new RunRecord(started, DateTime.Now, Kind, 0, problem is null ? 0 : 1, freed, false, log));
        return problem is null ? new(ShrinkState.Done, freed) : new(ShrinkState.Failed, 0, problem);
    }
}
