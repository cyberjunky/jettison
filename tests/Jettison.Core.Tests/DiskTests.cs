using Jettison.Core.Cleaning;
using Jettison.Core.Scanning;
using Jettison.Core.Sys;

namespace Jettison.Core.Tests;

[TestClass]
public class DiskTests
{
    private static readonly string Big = new string('a', 1 << 20), Other = new string('a', (1 << 20) - 1) + "b";

    /// <summary>The same size and the same start and end: only reading everything shows the difference.</summary>
    private static readonly string Middle = new string('a', 1 << 19) + "b" + new string('a', (1 << 19) - 1);

    private static DiskUsage Large(Sandbox pc, string? folder = null) => new DiskExplorer(pc.Context).FindLarge(folder ?? pc.Context["SYSTEMDRIVE"], null, CancellationToken.None);
    private static List<DuplicateGroup> Duplicates(Sandbox pc, string? folder = null) =>
        new DiskExplorer(pc.Context).FindDuplicates(folder ?? pc.Context["SYSTEMDRIVE"], null, CancellationToken.None);
    private static Task<MoveReport> Move(Sandbox pc, IReadOnlyList<DiskFile> files, IReadOnlyList<DuplicateGroup>? groups = null) =>
        new FileMover(pc.Context, pc.Data).MoveAsync(files, groups, 0, null, CancellationToken.None);

    [TestMethod]
    public async Task FolderSizesAddUpAndFollowWhatIsMoved()
    {
        using var pc = new Sandbox();
        string film = pc.File_("USERPROFILE", @"Videos\trip\film.mp4", content: new string('x', 3000));
        pc.File_("USERPROFILE", @"Videos\clip.mp4", content: new string('x', 500));
        var usage = Large(pc, pc.Context["USERPROFILE"]);
        var videos = usage.Root.Folders.Single(f => f.Name == "Videos");
        Assert.AreEqual((3500L, 2, 500L, 1), (videos.Size, videos.Files, videos.OwnSize, videos.OwnFiles));
        Assert.AreEqual(Path.GetDirectoryName(film), videos.Folders.Single().Path);
        Assert.AreEqual(film, usage.Files[0].Path);

        var report = await Move(pc, [usage.Files[0]]);
        usage.Remove(report.Moved);
        Assert.IsFalse(File.Exists(film));
        Assert.AreEqual((500L, 1), (videos.Size, videos.Files));
        Assert.AreEqual((500L, 1), (usage.Root.Size, usage.Root.Files));
        Assert.AreEqual(0, videos.Folders.Single().Size);
        Assert.AreEqual(FileMover.Kind, pc.Data.LoadHistory().Single().Kind);
    }

    [TestMethod]
    public async Task WhatBelongsToWindowsOrAProgramIsShownButStays()
    {
        using var pc = new Sandbox();
        string[] stay =
        [
            pc.File_("WINDIR", @"System32\big.dll"), pc.File_("PROGRAMFILES", @"App\data.bin"), pc.File_("PROGRAMDATA", @"App\data.bin"),
            pc.File_("LOCALAPPDATA", @"App\data.bin"), pc.File_("USERPROFILE", @"project\.git\objects\pack.bin"), pc.File_("USERPROFILE", @"Keep\mine.bin"),
            Path.Combine(pc.Context["SYSTEMDRIVE"], "Users", "Ben", "AppData", "Local", "x.bin"),
        ];
        Directory.CreateDirectory(Path.GetDirectoryName(stay[^1])!);
        File.WriteAllText(stay[^1], "data");
        string free = pc.File_("USERPROFILE", @"Documents\free.bin");
        pc.Settings.Exclusions.Add(pc.Path_("USERPROFILE", "Keep"));

        var files = Large(pc).Files;
        CollectionAssert.IsSubsetOf(stay, files.Where(f => f.Protected is not null).Select(f => f.Path).ToArray());
        Assert.IsNull(files.Single(f => f.Path == free).Protected);
        var report = await Move(pc, files);
        Assert.IsTrue(stay.All(File.Exists));
        Assert.AreEqual(free, report.Moved.Single().Path);
    }

    [TestMethod]
    public async Task AFileThatChangedOrMovedBehindALinkStays()
    {
        using var pc = new Sandbox();
        string changed = pc.File_("USERPROFILE", @"a\changed.bin"), linked = pc.File_("USERPROFILE", @"b\linked.bin");
        var files = Large(pc, pc.Context["USERPROFILE"]).Files;
        File.AppendAllText(changed, "more");
        string folder = Path.GetDirectoryName(linked)!, target = Path.Combine(pc.Root, "elsewhere");
        Directory.Move(folder, target);
        using (var link = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe", $"/c mklink /J \"{folder}\" \"{target}\"") { CreateNoWindow = true })!) link.WaitForExit();
        Assert.IsTrue(File.Exists(linked));
        var report = await Move(pc, files);
        Assert.IsEmpty(report.Moved);
        Assert.AreEqual(2, report.Kept);
        Directory.Delete(folder);   // only the link
    }

    [TestMethod]
    public void OnlyFilesWithTheSameContentsAreDuplicates()
    {
        using var pc = new Sandbox();
        string newer = pc.File_("USERPROFILE", @"Pictures\copy.jpg", 10, Big), older = pc.File_("USERPROFILE", @"Pictures\photo.jpg", 50, Big);
        pc.File_("USERPROFILE", @"Pictures\other.jpg", content: Other);
        pc.File_("USERPROFILE", @"Pictures\middle.jpg", content: Middle);
        pc.File_("USERPROFILE", @"small1.txt");
        pc.File_("USERPROFILE", @"small2.txt");
        pc.File_("LOCALAPPDATA", @"App\copy.jpg", content: Big);
        pc.File_("USERPROFILE", @"web\node_modules\copy.jpg", content: Big);
        pc.File_("USERPROFILE", @"code\.git\copy.jpg", content: Big);
        var group = Duplicates(pc).Single();
        CollectionAssert.AreEqual(new[] { older, newer }, group.Files.Select(f => f.Path).ToArray(), "oldest first");
        Assert.AreEqual(1 << 20, group.Extra);
    }

    [TestMethod]
    public void TwoNamesForOneFileAreNotDuplicates()
    {
        using var pc = new Sandbox();
        string file = pc.File_("USERPROFILE", "one.bin", content: Big);
        using (var link = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe", $"/c mklink /H \"{pc.Path_("USERPROFILE", "two.bin")}\" \"{file}\"") { CreateNoWindow = true })!) link.WaitForExit();
        Assert.IsTrue(File.Exists(pc.Path_("USERPROFILE", "two.bin")));
        Assert.IsEmpty(Duplicates(pc));
    }

    [TestMethod]
    public async Task OneCopyAlwaysStays()
    {
        using var pc = new Sandbox();
        string[] paths = [.. Enumerable.Range(1, 3).Select(i => pc.File_("USERPROFILE", $"{i}.bin", 100 - i, Big))];
        var groups = Duplicates(pc);
        var files = groups.Single().Files;

        Assert.IsEmpty((await Move(pc, files, groups)).Moved, "all of them");
        File.Delete(paths[0]);
        Assert.IsEmpty((await Move(pc, [files[1], files[2]], groups)).Moved, "the one that should stay is gone");
        var report = await Move(pc, [files[1]], groups);
        Assert.AreEqual(paths[1], report.Moved.Single().Path);
        Assert.IsTrue(File.Exists(paths[2]));
    }
}
