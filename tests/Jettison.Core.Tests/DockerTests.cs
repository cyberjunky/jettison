using System.Net;
using Jettison.Core.Cleaning;
using Jettison.Core.Model;
using Jettison.Core.Sys;

namespace Jettison.Core.Tests;

[TestClass]
public class DockerTests
{
    /// <summary>Answers like the Docker Engine and remembers what was asked to change.</summary>
    private sealed class FakeEngine : HttpMessageHandler
    {
        public Dictionary<string, string> Answers { get; } = new()
        {
            ["containers/json"] = """
                [ { "Id": "c-old", "Names": ["/old"], "Image": "app:1", "ImageID": "sha256:app", "State": "exited", "SizeRw": 100 },
                  { "Id": "c-new", "Names": ["/new"], "Image": "app:1", "ImageID": "sha256:app", "State": "exited" },
                  { "Id": "c-never", "Names": ["/never"], "Image": "app:1", "ImageID": "sha256:app", "State": "created" },
                  { "Id": "c-run", "Names": ["/run"], "Image": "app:1", "ImageID": "sha256:app", "State": "running" } ]
                """,
            ["containers/c-old/json"] = """{ "Created": "2020-01-01T00:00:00Z", "State": { "FinishedAt": "2020-02-01T00:00:00.123456789Z" } }""",
            ["containers/c-new/json"] = $$"""{ "Created": "2020-01-01T00:00:00Z", "State": { "FinishedAt": "{{DateTime.UtcNow:O}}" } }""",
            ["containers/c-never/json"] = """{ "Created": "2020-01-01T00:00:00Z", "State": { "FinishedAt": "0001-01-01T00:00:00Z" } }""",
            ["system/df"] = """
                { "Images": [ { "Id": "sha256:app", "RepoTags": ["app:1"], "Size": 1000, "SharedSize": 0, "Containers": 4 },
                              { "Id": "sha256:unused", "RepoTags": ["db:1", "db:latest"], "Size": 1000, "SharedSize": 300, "Containers": 0 },
                              { "Id": "sha256:untagged", "RepoTags": null, "Size": 500, "SharedSize": -1, "Containers": 0 } ],
                  "Volumes": [ { "Name": "used", "CreatedAt": "2025-01-01T00:00:00Z", "UsageData": { "RefCount": 1, "Size": 10 } },
                               { "Name": "unused", "CreatedAt": "2025-01-01T00:00:00Z", "UsageData": { "RefCount": 0, "Size": 20 } } ],
                  "BuildCache": [ { "InUse": false, "Shared": false, "Size": 7 }, { "InUse": true, "Shared": false, "Size": 70 }, { "InUse": false, "Shared": true, "Size": 700 } ] }
                """,
            ["images/db:1/json"] = """{ "Id": "sha256:unused" }""",
            ["images/db:latest/json"] = """{ "Id": "sha256:unused" }""",
            ["volumes/unused"] = """{ "Name": "unused", "CreatedAt": "2025-01-01T00:00:00Z" }""",
            ["build/prune"] = """{ "SpaceReclaimed": 6 }""",
        };
        public List<string> Changes { get; } = [];
        public string? Refuse { get; set; }
        public bool Down { get; set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            if (Down) throw new HttpRequestException("no pipe");
            string path = request.RequestUri!.AbsolutePath.TrimStart('/');
            if (path == "_ping") return Answer(HttpStatusCode.OK, "OK");
            Assert.StartsWith("v1.44/", path);
            path = path["v1.44/".Length..];
            if (request.Method != HttpMethod.Get)
            {
                if (Refuse is not null) return Answer(HttpStatusCode.Conflict, $$"""{ "message": "{{Refuse}}" }""");
                Changes.Add($"{request.Method} {path}{request.RequestUri.Query}");
                if (request.Method == HttpMethod.Delete) return Answer(HttpStatusCode.NoContent, "");
            }
            return Answers.TryGetValue(path, out var json) ? Answer(HttpStatusCode.OK, json) : Answer(HttpStatusCode.NotFound, "{}");
        }

        private static Task<HttpResponseMessage> Answer(HttpStatusCode code, string text) => Task.FromResult(new HttpResponseMessage(code) { Content = new StringContent(text) });
    }

    private readonly FakeEngine _engine = new();

    private Sandbox Pc() => new(docker: new DockerEngine(_engine));

    /// <summary>Finds the disk file like the real one, but it is not a real disk.</summary>
    private sealed class FakeDesktop : DockerDesktop
    {
        public List<string> Steps { get; } = [];
        public bool Free { get; set; } = true;
        public long Unused { get; set; } = 50 << 20;
        public string? Problem { get; set; }

        public override string? MarkFree(CancellationToken ct) { Steps.Add("mark"); return null; }
        public override bool IsFree(string path) => Free;
        public override long Reclaimable(string path) => Unused;
        public override string? Compact(string path)
        {
            Steps.Add("compact");
            if (Problem is null) using (var f = File.OpenWrite(path)) f.SetLength(400);
            return Problem;
        }
    }

    private readonly FakeDesktop _desktop = new();

    private Sandbox PcWithDisk()
    {
        var pc = new Sandbox(docker: new DockerEngine(_engine), dockerDesktop: _desktop);
        pc.File_("LOCALAPPDATA", @"Docker\wsl\disk\docker_data.vhdx", content: new string('x', 1000));
        using var key = pc.Key(Microsoft.Win32.RegistryHive.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\Lxss\{1}");
        key.SetValue("DistributionName", "docker-desktop");
        key.SetValue("BasePath", @"\\?\" + pc.Path_("LOCALAPPDATA", @"Docker\wsl\main"));
        return pc;
    }

    [TestMethod]
    public async Task CleaningInDockerMarksTheSpaceAndPlansTheRest()
    {
        using var pc = PcWithDisk();
        var report = await pc.CleanAsync((await pc.ScanAsync()).In("docker.images"));
        CollectionAssert.AreEqual(new[] { "mark" }, _desktop.Steps);
        Assert.IsTrue(report.ShrinkDockerDisk);
        Assert.AreEqual((700L, 0L), (report.DockerFreed, report.BytesFreed), "Windows does not have it back yet");
    }

    [TestMethod]
    public async Task UnusedSpaceIsFoundWithoutDocker()
    {
        _engine.Down = true;
        using var pc = PcWithDisk();
        var disk = (await pc.ScanAsync()).In("docker.disk").Single();
        Assert.AreEqual(50 << 20, disk.Size);
        Assert.IsFalse(disk.Selected);
        var report = await pc.CleanAsync(disk);
        Assert.IsTrue(report.ShrinkDockerDisk);
        Assert.Contains(disk, report.Done);
        Assert.IsEmpty(_desktop.Steps, "nothing starts WSL");
        _desktop.Unused = 1 << 20;
        Assert.IsEmpty((await pc.ScanAsync()).In("docker.disk"), "a little is normal");
    }

    [TestMethod]
    public void TheFileIsMadeSmallerWhenDockerDoesNotUseIt()
    {
        using var pc = PcWithDisk();
        var shrinker = new DockerShrinker(pc.Context, pc.Data);
        _desktop.Free = false;
        Assert.AreEqual(ShrinkState.Waiting, shrinker.TryShrink().State);
        Assert.IsEmpty(_desktop.Steps);
        _desktop.Free = true;
        Assert.AreEqual(new ShrinkResult(ShrinkState.Done, 600), shrinker.TryShrink());
        Assert.AreEqual(600, pc.Data.LoadHistory().Single().BytesFreed);
        _desktop.Problem = "broken";
        Assert.AreEqual(new ShrinkResult(ShrinkState.Failed, 0, "broken"), shrinker.TryShrink());
        _desktop.Unused = 0;
        Assert.AreEqual(ShrinkState.NothingToDo, shrinker.TryShrink().State);
    }

    [TestMethod]
    public void ARealDiskIsReadAndCompacted()
    {
        using var pc = new Sandbox();
        var docker = new DockerDesktop();
        string path = Path.Combine(pc.Root, "real.vhdx");
        VirtualDisk.Create(path, 64L << 20);
        Assert.AreEqual(0, docker.Reclaimable(path));
        Assert.IsTrue(docker.IsFree(path));
        Assert.IsNull(docker.Compact(path));
        using (new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.Read)) Assert.IsFalse(docker.IsFree(path));
        File.WriteAllText(path, "not a disk");
        Assert.AreEqual(0, docker.Reclaimable(path));
        Assert.IsNotNull(docker.Compact(path));
    }

    [TestMethod]
    public async Task OnlyWhatDockerDoesNotUseIsFound()
    {
        using var pc = Pc();
        var result = await pc.ScanAsync();
        Assert.IsEmpty(result.Problems);
        CollectionAssert.AreEquivalent(new[] { "old", "never" }, result.In("docker.containers").Select(f => f.Title).ToArray());
        var image = result.In("docker.images").Single();
        Assert.AreEqual("db:1, db:latest", image.Title);
        Assert.AreEqual(700, image.Size, "shared layers stay");
        Assert.AreEqual(500, result.In("docker.dangling").Single().Size);
        Assert.AreEqual("unused", result.In("docker.volumes").Single().Title);
        Assert.AreEqual(7, result.In("docker.buildcache").Single().Size);
        Assert.IsEmpty(_engine.Changes, "a scan only reads");
        Assert.IsFalse(result.All.OfType<DockerFinding>().Any(f => f.Selected));
    }

    [TestMethod]
    public async Task VolumesAreNeverSelected()
    {
        using var pc = Pc();
        pc.Settings.Categories["docker.volumes"] = pc.Settings.Categories["docker.images"] = true;
        var result = await pc.ScanAsync();
        Assert.IsTrue(result.In("docker.images").Single().Selected);
        Assert.IsFalse(result.In("docker.volumes").Single().Selected);
    }

    [TestMethod]
    public async Task EverythingFoundIsRemovedWithoutForce()
    {
        using var pc = Pc();
        var report = await pc.CleanAsync((await pc.ScanAsync()).All.OfType<DockerFinding>());
        CollectionAssert.AreEquivalent(new[]
        {
            "DELETE containers/c-old", "DELETE containers/c-never", "DELETE images/db:1", "DELETE images/db:latest", "DELETE images/sha256:untagged",
            "DELETE volumes/unused", "POST build/prune?all=true",
        }, _engine.Changes);
        Assert.AreEqual(6, report.Removed);
        Assert.AreEqual(100 + 700 + 500 + 20 + 6, report.BytesFreed);
        Assert.IsNull(report.BackupFolder);
    }

    [TestMethod]
    public async Task WhatChangedSinceTheScanStays()
    {
        using var pc = Pc();
        var result = await pc.ScanAsync();
        _engine.Answers["images/db:latest/json"] = """{ "Id": "sha256:newer" }""";
        _engine.Answers["volumes/unused"] = """{ "Name": "unused", "CreatedAt": "2026-01-01T00:00:00Z" }""";
        _engine.Answers["images/sha256:untagged/json"] = """{ "Id": "sha256:untagged", "RepoTags": ["now:tagged"] }""";
        var report = await pc.CleanAsync([.. result.In("docker.images"), .. result.In("docker.volumes"), .. result.In("docker.dangling")]);
        Assert.IsEmpty(_engine.Changes);
        Assert.AreEqual(3, report.Skipped);
        Assert.IsEmpty(report.Done);
    }

    [TestMethod]
    public async Task WhatDockerRefusesStaysWithItsReason()
    {
        using var pc = Pc();
        var result = await pc.ScanAsync();
        _engine.Refuse = "volume is in use";
        var report = await pc.CleanAsync(result.In("docker.volumes"));
        Assert.AreEqual(0, report.Removed);
        Assert.AreEqual(1, report.Skipped);
        StringAssert.Contains(File.ReadAllText(report.LogFile!), "volume is in use");
    }

    [TestMethod]
    public async Task WithoutDockerNothingIsFoundAndNothingFails()
    {
        _engine.Down = true;
        using var pc = Pc();
        var result = await pc.ScanAsync();
        Assert.IsEmpty(result.Problems);
        Assert.IsEmpty(result.All.OfType<DockerFinding>());
    }
}
