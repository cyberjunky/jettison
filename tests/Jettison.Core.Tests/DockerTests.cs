using System.Net;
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

    /// <summary>Finds the disk file like the real one, but there is no Docker Desktop to stop and the file is not a real disk.</summary>
    private sealed class FakeDesktop : DockerDesktop
    {
        public List<string> Steps { get; } = [];
        public bool Running { get; set; } = true;
        public string? StopProblem { get; set; }
        public string? CompactProblem { get; set; }

        public override bool IsRunning() => Running;

        protected override string? Stop(CleanContext context, out string? app, CancellationToken ct)
        {
            app = StopProblem is null ? "app" : null;
            Steps.Add("stop");
            return StopProblem;
        }

        protected override void Start(string app) => Steps.Add("start");

        protected override string? Compact(string path)
        {
            Steps.Add("compact");
            if (CompactProblem is null) using (var f = File.OpenWrite(path)) f.SetLength(400);
            return CompactProblem;
        }

        public string? RealCompact(string path) => base.Compact(path);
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
    public async Task TheDiskFileIsMadeSmallerAfterEverythingElse()
    {
        using var pc = PcWithDisk();
        var result = await pc.ScanAsync();
        var disk = (DockerFinding)result.In("docker.disk").Single();
        Assert.AreEqual(1000, disk.FileSize);
        Assert.AreEqual(1, disk.RunningContainers);
        Assert.IsFalse(disk.Selected);

        var report = await pc.CleanAsync([disk, .. result.In("docker.images")]);
        CollectionAssert.AreEqual(new[] { "stop", "compact", "start" }, _desktop.Steps);
        CollectionAssert.AreEqual(new[] { "DELETE images/db:1", "DELETE images/db:latest" }, _engine.Changes);
        Assert.AreEqual(600, report.BytesFreed, "what Windows got back, not what Docker removed inside");
        Assert.AreEqual(600, report.DockerDiskFreed);
        StringAssert.Matches(File.ReadAllText(report.LogFile!), new(@"removed .*shrunk ", System.Text.RegularExpressions.RegexOptions.Singleline));
    }

    [TestMethod]
    public async Task DockerStartsAgainWhenTheDiskCannotBeMadeSmaller()
    {
        using var pc = PcWithDisk();
        _desktop.CompactProblem = "broken";
        var result = await pc.ScanAsync();
        var report = await pc.CleanAsync([.. result.In("docker.images"), .. result.In("docker.disk")]);
        CollectionAssert.AreEqual(new[] { "stop", "compact", "start" }, _desktop.Steps);
        Assert.AreEqual(700, report.BytesFreed);
        Assert.IsNull(report.DockerDiskFreed);
        Assert.AreEqual(1, report.Skipped);
    }

    [TestMethod]
    public async Task TheDiskStaysWhenDockerDoesNotStop()
    {
        using var pc = PcWithDisk();
        _desktop.StopProblem = "still busy";
        var report = await pc.CleanAsync((await pc.ScanAsync()).In("docker.disk"));
        CollectionAssert.AreEqual(new[] { "stop" }, _desktop.Steps);
        Assert.AreEqual(0, report.BytesFreed);
        StringAssert.Contains(File.ReadAllText(report.LogFile!), "still busy");
    }

    [TestMethod]
    public async Task TheDiskIsAlsoFoundWhenDockerDoesNotRun()
    {
        _engine.Down = true;
        _desktop.Running = false;
        using var pc = PcWithDisk();
        await pc.CleanAsync((await pc.ScanAsync()).In("docker.disk"));
        CollectionAssert.AreEqual(new[] { "compact" }, _desktop.Steps, "what did not run is not started");
    }

    [TestMethod]
    [DataRow("""{ "EngineTypeWindows": "wsl2" }""", 2)]
    [DataRow("""{ "WslEngineEnabled": true }""", 2)]
    [DataRow("""{ "EngineTypeWindows": "hyperv" }""", 0)]
    [DataRow("{}", 0)]
    [DataRow("not json", 0)]
    public async Task DisksOfAnotherEngineAreOnlyFoundWhenDockerUsesWsl(string settings, int expected)
    {
        using var pc = PcWithDisk();
        pc.File_("APPDATA", @"Docker\settings-store.json", content: settings);
        string hyperV = pc.File_("PROGRAMDATA", @"DockerDesktop\vm-data\DockerDesktop.vhdx");
        pc.File_("LOCALAPPDATA", @"Docker\wsl\data\ext4.vhdx");
        pc.Settings.Categories["docker.olddisks"] = true;
        var found = (await pc.ScanAsync()).In("docker.olddisks");
        Assert.HasCount(expected, found);
        Assert.IsFalse(found.Any(f => f.Selected), "never selected for the user");
        if (expected == 0) return;
        var report = await pc.CleanAsync(found);
        Assert.IsFalse(File.Exists(hyperV));
        Assert.IsNotNull(report.BackupFolder);
        Assert.IsTrue(File.Exists(pc.Path_("LOCALAPPDATA", @"Docker\wsl\disk\docker_data.vhdx")));
    }

    [TestMethod]
    public void WindowsCompactsARealDiskWithoutAdministratorRights()
    {
        using var pc = new Sandbox();
        string path = Path.Combine(pc.Root, "real.vhdx");
        VirtualDisk.Create(path, 64L << 20);
        Assert.IsNull(_desktop.RealCompact(path));
        File.WriteAllText(path, "not a disk");
        StringAssert.Contains(_desktop.RealCompact(path), "could not be made smaller");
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
