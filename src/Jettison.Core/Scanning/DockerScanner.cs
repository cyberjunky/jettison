using Jettison.Core.Model;
using Jettison.Core.Sys;

namespace Jettison.Core.Scanning;

/// <summary>Finds what Docker keeps without using it. None of it can be backed up, so nothing is selected by default.</summary>
public sealed class DockerScanner(CleanContext context)
{
    public static Category Containers { get; } = Cat("docker.containers", "Stopped containers",
        "Containers that have not run for some days. Files that were changed inside them are lost; volumes are kept.", "");
    public static Category Dangling { get; } = Cat("docker.dangling", "Untagged images",
        "Old versions of images, left behind when a newer one was built or downloaded.", "");
    public static Category Images { get; } = Cat("docker.images", "Unused images",
        "Images without a container. Docker can download them again, but not the ones you built yourself.", "");
    public static Category BuildCache { get; } = Cat("docker.buildcache", "Docker build cache",
        "Steps of earlier builds. The next build takes longer.", "");
    public static Category Volumes { get; } = Cat("docker.volumes", "Unused volumes",
        "Data of containers that are gone, such as databases. This cannot be undone: only remove what you recognize.", "", Safety.Careful);

    public static Category Disk { get; } = Cat("docker.disk", "Docker disk file",
        "Docker keeps everything in one file, which does not get smaller by itself when you remove something. This gives the free part back to Windows. Docker Desktop restarts, and nothing in it is removed.", "\uEDA2");
    public static Category OldDisks { get; } = Cat("docker.olddisks", "Disks of another Docker engine",
        "Left from when Docker used Hyper-V or an older version. All containers, images and volumes of that time are in it.", "\uEDA2", Safety.Careful);

    /// <summary>The disk comes last: first remove, then make it smaller.</summary>
    public static IReadOnlyList<Category> Categories { get; } = [Containers, Dangling, Images, BuildCache, Volumes, Disk, OldDisks];

    private static Category Cat(string id, string name, string description, string glyph, Safety safety = Safety.Review) =>
        new(id, CleanArea.Files, "Docker", name, description, safety) { Glyph = glyph };

    public List<Finding> Scan(PathGuard guard, CancellationToken ct)
    {
        var found = new List<Finding>();
        DockerContainer[] containers = [];
        if (context.Docker is { } docker && docker.IsRunning(ct))
        {
            containers = docker.Containers(ct);
            ScanEngine(docker, containers, found, ct);
        }
        ScanDisks(guard, containers.Count(c => c.State is "running" or "paused" or "restarting"), found);
        return found;
    }

    private void ScanDisks(PathGuard guard, int running, List<Finding> found)
    {
        if (context.DockerDesktop is not { } desktop) return;
        var disk = desktop.FindDisk(context);
        if (disk is not null && !guard.IsExcluded(disk.Path))
            found.Add(new DockerFinding
            {
                CategoryId = Disk.Id, Kind = DockerKind.Disk, Id = disk.Path, Title = "Docker disk file", Location = disk.Path, TotalSize = 0, FileSize = disk.Size,
                RunningContainers = running,
                Reason = $"Now {Format.Bytes(disk.Size)}. How much of that is free shows afterwards."
                    + (running == 0 ? "" : $" {Format.Count(running, "running container")} will stop."),
            });

        // Only when it is certain that Docker uses something else now.
        if (disk is null || !desktop.UsesWsl(context)) return;
        foreach (var (path, admin) in new[]
                 {
                     (Path.Combine(context["PROGRAMDATA"], "DockerDesktop", "vm-data", "DockerDesktop.vhdx"), true),
                     (Path.Combine(context["LOCALAPPDATA"], "Docker", "wsl", "data", "ext4.vhdx"), false),
                 })
        {
            var file = new FileInfo(path);
            if (!file.Exists || FileSystem.IsLink(file) || path.Equals(disk.Path, StringComparison.OrdinalIgnoreCase) || guard.Refuse(path, [path]) is not null) continue;
            found.Add(new FileFinding
            {
                CategoryId = OldDisks.Id, Title = admin ? "Hyper-V" : "Older version of Docker Desktop", Location = path, Roots = [path], Files = [FileSystem.Entry(file)],
                NeedsAdmin = admin, Reason = $"Last used {file.LastWriteTime:d}. Docker uses {disk.Path} now.",
            });
        }
    }

    private void ScanEngine(DockerEngine docker, DockerContainer[] containers, List<Finding> found, CancellationToken ct)
    {
        var cutoff = DateTime.UtcNow.AddDays(-context.Settings.TempDays);
        foreach (var c in containers.Where(c => c.State is "exited" or "created" or "dead"))
        {
            if (docker.Container(c.Id, ct) is not { } details) continue;
            // A container that never ran "finished" in the year 1.
            var last = details.State.FinishedAt > details.Created ? details.State.FinishedAt : details.Created;
            if (last.ToUniversalTime() > cutoff) continue;
            Add(Containers, DockerKind.Container, c.Id, c.Names is [var name, ..] ? name.TrimStart('/') : Short(c.Id),
                $"Image {c.Image}", $"Last used {last.ToLocalTime():d}.", c.SizeRw);
        }

        var usage = docker.Usage(ct);
        var used = containers.Select(c => c.ImageID).ToHashSet();
        foreach (var image in usage.Images ?? [])
        {
            if (image.Containers > 0 || used.Contains(image.Id)) continue;
            // Layers that other images use too stay on the disk.
            long size = image.Size - Math.Max(0, image.SharedSize);
            if (image.RepoTags is { Length: > 0 } tags) Add(Images, DockerKind.Image, image.Id, string.Join(", ", tags), Short(image.Id), "", size, tags);
            else Add(Dangling, DockerKind.Image, image.Id, Short(image.Id), image.Id, "", size);
        }

        // Parts that are shared with images do not free anything.
        long cache = (usage.BuildCache ?? []).Where(b => b is { InUse: false, Shared: false }).Sum(b => b.Size);
        if (cache > 0) Add(BuildCache, DockerKind.BuildCache, "", "Build cache", "Docker", "", cache);

        foreach (var volume in (usage.Volumes ?? []).Where(v => v.UsageData is { RefCount: 0 }))
            Add(Volumes, DockerKind.Volume, volume.Name, volume.Name, "Docker volume",
                DateTime.TryParse(volume.CreatedAt, out var made) ? $"Made {made:d}." : "", volume.UsageData!.Size, created: volume.CreatedAt);

        void Add(Category category, DockerKind kind, string id, string title, string location, string reason, long size, string[]? tags = null, string? created = null) =>
            found.Add(new DockerFinding
            {
                CategoryId = category.Id, Kind = kind, Id = id, Title = title, Location = location, Reason = reason,
                TotalSize = Math.Max(0, size), Tags = tags ?? [], Created = created,
            });
    }

    private static string Short(string id) => id.Replace("sha256:", "") is { Length: > 12 } hash ? hash[..12] : id;

    /// <summary>Removes one finding if it is still the same and not in use. Returns the bytes freed, or null with the reason why it stays.</summary>
    public (long? Freed, string Why) Remove(DockerFinding f, CancellationToken ct)
    {
        if (f.Kind == DockerKind.Disk) return context.DockerDesktop?.Shrink(context, f.Id, ct) ?? (null, "Docker Desktop is not installed");
        if (context.Docker is not { } docker) return (null, "Docker is not running");
        switch (f.Kind)
        {
            case DockerKind.Container:
                docker.RemoveContainer(f.Id, ct);   // refused when it runs again
                break;
            case DockerKind.Image:
                if (docker.Containers(ct).Any(c => c.ImageID == f.Id)) return (null, "in use");
                if (f.Tags.Count == 0)
                {
                    if (docker.Image(f.Id, ct) is { RepoTags.Length: > 0 }) return (null, "changed since the scan");
                    docker.RemoveImage(f.Id, ct);
                    break;
                }
                // A tag can have moved to a newer image.
                foreach (string tag in f.Tags)
                    if (docker.Image(tag, ct) is { } now && now.Id != f.Id) return (null, "changed since the scan");
                foreach (string tag in f.Tags) docker.RemoveImage(tag, ct);
                break;
            case DockerKind.Volume:
                if (docker.Volume(f.Id, ct) is { } volume && volume.CreatedAt != f.Created) return (null, "changed since the scan");
                docker.RemoveVolume(f.Id, ct);   // refused when a container uses it
                break;
            case DockerKind.BuildCache:
                return (docker.PruneBuildCache(ct), "");
        }
        return (f.Size, "");
    }
}
