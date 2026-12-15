using System.Diagnostics;
using Jettison.Core.Cleaning;
using Jettison.Core.Config;
using Jettison.Core.Model;
using Jettison.Core.Scanning;
using Jettison.Core.Sys;
using Microsoft.Win32;

namespace Jettison.Core.Tests;

[TestClass]
public class CleaningTests
{
    private const string Cv = @"Software\Microsoft\Windows\CurrentVersion";

    private static void MakeJunction(string link, string target)
    {
        using var p = Process.Start(new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{link}\" \"{target}\"") { CreateNoWindow = true, RedirectStandardOutput = true })!;
        p.WaitForExit();
        Assert.AreEqual(0, p.ExitCode);
    }

    // ------------------------------------------------------------------ files

    [TestMethod]
    public async Task OldTemporaryFilesAreRemovedAndNewOnesStay()
    {
        using var pc = new Sandbox();
        string old = pc.File_("TEMP", @"setup\a.tmp"), fresh = pc.File_("TEMP", "b.tmp", ageDays: 1);
        string unpacked = pc.File_("TEMP", "c.tmp");
        File.SetCreationTimeUtc(unpacked, DateTime.UtcNow);   // old date from an archive, but new on this PC
        pc.AgeFolders(pc.Path_("TEMP", "setup"));

        var result = await pc.ScanAsync();
        var report = await pc.CleanAsync(result.In("windows.temp"));

        Assert.AreEqual(1, report.Removed);
        Assert.IsFalse(File.Exists(old));
        Assert.IsFalse(Directory.Exists(Path.GetDirectoryName(old)));
        Assert.IsTrue(File.Exists(fresh));
        Assert.IsTrue(File.Exists(unpacked));
        Assert.IsTrue(Directory.Exists(pc.Context["TEMP"]));
        Assert.IsEmpty(pc.Backups.List(), "temporary files are not backed up by default");
    }

    [TestMethod]
    public async Task FilesBehindAJunctionAreNeverTouched()
    {
        using var pc = new Sandbox();
        string precious = pc.File_("USERPROFILE", @"Documents\thesis.docx");
        MakeJunction(pc.Path_("TEMP", "link"), Path.GetDirectoryName(precious)!);
        pc.File_("TEMP", "a.tmp");

        var result = await pc.ScanAsync();
        Assert.AreEqual(1, result.In("windows.temp").Sum(f => f.Count));
        await pc.CleanAsync(result.In("windows.temp"));
        Assert.IsTrue(File.Exists(precious));
    }

    [TestMethod]
    public async Task AFolderReplacedByAJunctionAfterTheScanIsNotFollowed()
    {
        using var pc = new Sandbox();
        string scanned = pc.File_("TEMP", @"victim\a.txt");
        string other = pc.File_("WINDIR", @"System32\a.txt");
        File.SetLastWriteTimeUtc(other, File.GetLastWriteTimeUtc(scanned));   // same size and time: only the path differs
        var result = await pc.ScanAsync();

        string folder = Path.GetDirectoryName(scanned)!;
        Directory.Delete(folder, recursive: true);
        MakeJunction(folder, Path.GetDirectoryName(other)!);

        var report = await pc.CleanAsync(result.In("windows.temp"));
        Assert.IsTrue(File.Exists(other));
        Assert.AreEqual(0, report.Removed);
        Assert.AreEqual(1, report.Skipped);
    }

    [TestMethod]
    public async Task FilesInUseOrChangedSinceTheScanStay()
    {
        using var pc = new Sandbox();
        string open = pc.File_("TEMP", "open.tmp"), changed = pc.File_("TEMP", "changed.tmp"), normal = pc.File_("TEMP", "normal.tmp");
        File.SetAttributes(normal, FileAttributes.ReadOnly);
        var result = await pc.ScanAsync();
        File.WriteAllText(changed, "something new");
        using (new FileStream(open, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
        {
            var report = await pc.CleanAsync(result.In("windows.temp"));
            Assert.AreEqual(1, report.Removed);
            Assert.AreEqual(2, report.Skipped);
            Assert.IsEmpty(report.Done);
            var rest = report.Left.Values.Single();
            Assert.AreEqual(2, rest.Count, "what is gone no longer counts");
            StringAssert.Contains(rest.Kept, "1 in use");
        }
        Assert.IsTrue(File.Exists(open));
        Assert.IsTrue(File.Exists(changed));
        Assert.IsFalse(File.Exists(normal));
    }

    [TestMethod]
    public async Task ExclusionsAreRespected()
    {
        using var pc = new Sandbox();
        string keep = pc.File_("TEMP", @"keep\a.tmp");
        pc.File_("TEMP", @"other\a.tmp");
        pc.Settings.Exclusions.Add(Path.GetDirectoryName(keep)!);
        var result = await pc.ScanAsync();
        Assert.AreEqual(1, result.In("windows.temp").Sum(f => f.Count));

        // Also when the exclusion was added after the scan.
        pc.Settings.Exclusions.Add(pc.Path_("TEMP", "other"));
        var report = await pc.CleanAsync(result.In("windows.temp"));
        Assert.AreEqual(0, report.Removed);
    }

    [TestMethod]
    public void TheGuardRefusesSystemAndPersonalFolders()
    {
        using var pc = new Sandbox();
        var guard = new PathGuard(pc.Context);
        string root = pc.Root;
        foreach (string path in (string[])
                 [
                     pc.Context["WINDIR"], pc.Path_("WINDIR", @"System32\kernel32.dll"), pc.Path_("WINDIR", @"SoftwareDistribution\DataStore\x"),
                     pc.Context["PROGRAMFILES"], pc.Context["USERPROFILE"], pc.Context["LOCALAPPDATA"], pc.Path_("APPDATA", "Microsoft"),
                     pc.Path_("USERPROFILE", @"Documents\a.txt"), pc.Path_("USERPROFILE", @"Documents\a.lnk"), pc.Path_("DESKTOP", "a.txt"),
                     root, @"C:\", @"C:\Windows\Temp\..\System32\a", @"\\server\share\a", "relative",
                 ])
            Assert.IsNotNull(guard.Refuse(path, [root]), path);

        Assert.IsNull(guard.Refuse(pc.Path_("DESKTOP", "a.lnk"), [root]));
        Assert.IsNull(guard.Refuse(pc.Path_("WINDIR", @"Temp\a"), [root]));
        Assert.IsNotNull(guard.Refuse(pc.Path_("TEMP", "a"), [pc.Context["PROGRAMFILES"]]), "outside its root");
    }

    [TestMethod]
    public async Task BrowserCachesAreFoundPerProfileAndHistoryStays()
    {
        using var pc = new Sandbox();
        const string data = @"Google\Chrome\User Data";
        pc.File_("LOCALAPPDATA", $@"{data}\Default\Cache\Cache_Data\f_1", ageDays: 0);
        pc.File_("LOCALAPPDATA", $@"{data}\Default\Code Cache\js\x", ageDays: 0);
        pc.File_("LOCALAPPDATA", $@"{data}\Profile 1\GPUCache\x", ageDays: 0);
        string history = pc.File_("LOCALAPPDATA", $@"{data}\Default\History");
        var found = (await pc.ScanAsync()).In("browser.chrome").Cast<FileFinding>().ToList();

        CollectionAssert.AreEquivalent(new[] { "Default", "Profile 1" }, found.Select(f => f.Title).ToList());
        Assert.AreEqual(3, found.Sum(f => f.Count));
        Assert.IsFalse(found.SelectMany(f => f.Files).Any(f => f.Path == history));
        Assert.IsTrue(found.All(f => f.Processes.Contains("chrome")));
    }

    [TestMethod]
    [DataRow("app.log", true)]
    [DataRow("app.log.3", true)]
    [DataRow("app.log.1.gz", true)]
    [DataRow("service.2024-01-01.log", true)]
    [DataRow("trace.etl", true)]
    [DataRow("setup-log.txt", true)]
    [DataRow("000003.log", false)]
    [DataRow("edb00012.log", false)]
    [DataRow("V01.log", false)]
    [DataRow("settings.json", false)]
    [DataRow("catalog.db", false)]
    [DataRow("notes.txt", false)]
    public void DatabaseLogsAreNotLogs(string name, bool expected) => Assert.AreEqual(expected, LogScanner.IsLog(name));

    [TestMethod]
    public async Task WithoutAdministratorRightsSystemFindingsAreNotSelected()
    {
        using var pc = new Sandbox(elevated: false);
        pc.File_("WINDIR", @"Temp\a.tmp");
        pc.File_("PROGRAMFILES", @"Gone App\readme.txt");
        pc.AgeFolders(pc.Path_("PROGRAMFILES", "Gone App"));
        var result = await pc.ScanAsync();
        Assert.IsEmpty(result.In("windows.systemtemp"));
        var leftover = result.In("leftovers.programs").Single();
        Assert.IsTrue(leftover.NeedsAdmin);
        var report = await pc.CleanAsync(leftover);
        Assert.AreEqual(0, report.Removed);
        Assert.IsTrue(Directory.Exists(leftover.Location));
    }

    // ------------------------------------------------------------------ leftovers and backup

    [TestMethod]
    public async Task LeftoverFoldersAreFoundBackedUpAndRestored()
    {
        using var pc = new Sandbox();
        string exe = pc.File_("PROGRAMFILES", @"Installed App\app.exe");
        using (var key = pc.Key(RegistryHive.LocalMachine, $@"{Cv}\Uninstall\InstalledApp"))
        {
            key.SetValue("DisplayName", "Installed App 2.0");
            key.SetValue("UninstallString", $"\"{Path.Combine(Path.GetDirectoryName(exe)!, "app.exe")}\" /uninstall");
        }
        pc.File_("APPDATA", @"InstalledApp\settings.ini");
        string gone = pc.File_("PROGRAMFILES", @"Zephyrwood\sub\readme.txt", content: new string('x', 5000));
        Directory.CreateDirectory(pc.Path_("PROGRAMFILES", @"Zephyrwood\empty"));
        pc.File_("APPDATA", @"Quillmark\recent.ini", ageDays: 3);
        var written = File.GetLastWriteTimeUtc(gone);

        var result = await pc.ScanAsync();
        var finding = result.In("leftovers.programs").Single();
        Assert.AreEqual("Zephyrwood", finding.Title);
        Assert.IsFalse(finding.Selected, "leftovers are never selected for the user");
        Assert.IsEmpty(result.In("leftovers.data"), "known by name, or changed recently");

        var report = await pc.CleanAsync(finding);
        Assert.IsFalse(Directory.Exists(pc.Path_("PROGRAMFILES", "Zephyrwood")));
        Assert.AreEqual(5000, report.BytesFreed);
        Assert.AreSame(finding, report.Done.Single());

        var backup = pc.Backups.List().Single();
        var restored = await pc.Backups.RestoreAsync(backup, backup.Manifest.Items, null, CancellationToken.None);
        Assert.IsEmpty(restored.Problems);
        Assert.AreEqual(5000, new FileInfo(gone).Length);
        Assert.IsTrue(Directory.Exists(pc.Path_("PROGRAMFILES", @"Zephyrwood\empty")));
        Assert.IsLessThan(3, Math.Abs((File.GetLastWriteTimeUtc(gone) - written).TotalSeconds));
        Assert.IsNotNull(pc.Backups.List().Single().Manifest.Restored);
    }

    [TestMethod]
    public async Task AnItemThatCannotBeBackedUpIsNotRemoved()
    {
        using var pc = new Sandbox();
        string gone = pc.File_("PROGRAMFILES", @"Zephyrwood\readme.txt");
        var finding = (await pc.ScanAsync()).In("leftovers.programs").Single();
        File.WriteAllText(pc.Backups.Folder, "a file where the backup folder should be");
        var report = await pc.CleanAsync(finding);
        Assert.IsTrue(File.Exists(gone));
        Assert.AreEqual(0, report.Removed);
        Assert.AreEqual(1, report.Skipped);
    }

    [TestMethod]
    public async Task RestoreKeepsFilesThatExistAgain()
    {
        using var pc = new Sandbox();
        string file = pc.File_("PROGRAMFILES", @"Zephyrwood\readme.txt");
        await pc.CleanAsync((await pc.ScanAsync()).In("leftovers.programs"));
        pc.File_("PROGRAMFILES", @"Zephyrwood\readme.txt", content: "newer");
        var backup = pc.Backups.List().Single();
        var report = await pc.Backups.RestoreAsync(backup, backup.Manifest.Items, null, CancellationToken.None);
        Assert.AreEqual(1, report.Kept);
        Assert.AreEqual("newer", File.ReadAllText(file));
    }

    [TestMethod]
    public async Task OldBackupsAreRemoved()
    {
        using var pc = new Sandbox();
        var writer = pc.Backups.Create(DateTime.Now.AddDays(-40));
        pc.File_("PROGRAMFILES", @"Zephyrwood\readme.txt");
        var finding = (await pc.ScanAsync()).In("leftovers.programs").Single();
        writer.AddRegistry(finding, "x");
        pc.Backups.Create(DateTime.Now).AddRegistry(finding, "x");
        Assert.AreEqual(1, pc.Backups.RemoveOlderThan(30));
        Assert.HasCount(1, pc.Backups.List());
    }

    [TestMethod]
    public async Task EverythingBacksUpTemporaryFilesToo()
    {
        using var pc = new Sandbox();
        pc.Settings.FileBackup = FileBackupMode.Everything;
        string file = pc.File_("TEMP", "a.tmp");
        await pc.CleanAsync((await pc.ScanAsync()).In("windows.temp"));
        Assert.IsFalse(File.Exists(file));
        var backup = pc.Backups.List().Single();
        await pc.Backups.RestoreAsync(backup, backup.Manifest.Items, null, CancellationToken.None);
        Assert.IsTrue(File.Exists(file));
    }

    [TestMethod]
    public async Task ACleanupThatRemovesNothingLeavesNoBackup()
    {
        using var pc = new Sandbox();
        string log = pc.File_("APPDATA", @"Some App\logs\app.log");
        var found = (await pc.ScanAsync()).In("logs.apps");
        Assert.HasCount(1, found);
        using (File.Open(log, FileMode.Open, FileAccess.Write, FileShare.ReadWrite))
            Assert.IsNull((await pc.CleanAsync(found)).BackupFolder);
        Assert.IsEmpty(pc.Backups.List());
        Assert.IsTrue(File.Exists(log));
    }

    [TestMethod]
    public void ProgramsGetTheirOwnNames()
    {
        Assert.AreEqual("Discord, Microsoft Edge and Visual Studio Code", ProgramNames.Join(["msedge", "Code", "discord", "msedge"]));
        Assert.AreEqual("Slack", ProgramNames.Join(["slack"]));
    }

    [TestMethod]
    public async Task BrokenShortcutsAreFound()
    {
        using var pc = new Sandbox();
        string target = pc.File_("PROGRAMFILES", @"Installed App\app.exe");
        Shortcut.Create(pc.Path_("DESKTOP", "Good.lnk"), target);
        Shortcut.Create(pc.Path_("DESKTOP", "Broken.lnk"), pc.Path_("PROGRAMFILES", @"Removed App\app.exe"));
        pc.File_("DESKTOP", "document.txt");
        var found = (await pc.ScanAsync()).In("leftovers.shortcuts");
        Assert.AreEqual("Broken", found.Single().Title);
        await pc.CleanAsync(found);
        Assert.IsFalse(File.Exists(pc.Path_("DESKTOP", "Broken.lnk")));
        Assert.IsTrue(File.Exists(pc.Path_("DESKTOP", "Good.lnk")));
    }

    // ------------------------------------------------------------------ registry

    [TestMethod]
    public async Task DeadRegistryEntriesAreFoundRemovedAndRestored()
    {
        using var pc = new Sandbox();
        string exe = pc.File_("PROGRAMFILES", @"Installed App\app.exe"), goneExe = pc.Path_("PROGRAMFILES", @"Removed App\app.exe");
        const string uninstall = Cv + @"\Uninstall", run = Cv + @"\Run";
        using (var k = pc.Key(RegistryHive.CurrentUser, uninstall + @"\Removed"))
        {
            k.SetValue("DisplayName", "Removed \"App\"");
            k.SetValue("UninstallString", goneExe + " /S");
            k.SetValue("Number", 42);
            k.SetValue("Big", 42L, RegistryValueKind.QWord);
            k.SetValue("Bytes", new byte[] { 1, 2, 255 });
            k.SetValue("List", new[] { "one", "two" });
            k.SetValue("Expand", @"%TEMP%\x", RegistryValueKind.ExpandString);
            using var sub = k.CreateSubKey("Sub");
            sub.SetValue("", "default value");
        }
        using (var k = pc.Key(RegistryHive.CurrentUser, uninstall + @"\Installed")) k.SetValue("UninstallString", $"\"{exe}\"");
        using (var k = pc.Key(RegistryHive.CurrentUser, uninstall + @"\Msi")) { k.SetValue("UninstallString", goneExe); k.SetValue("WindowsInstaller", 1); }
        using (var k = pc.Key(RegistryHive.CurrentUser, run))
        {
            k.SetValue("Dead", $"\"{goneExe}\" --tray");
            k.SetValue("Alive", exe + " --tray");
            k.SetValue("Relative", "something.exe");
            k.SetValue("Network", @"\\server\share\app.exe");
            k.SetValue("OtherDrive", @"B:\app.exe");
        }

        var result = await pc.ScanAsync();
        Assert.AreEqual("Removed \"App\"", result.In("registry.uninstall").Single().Title);
        Assert.AreEqual("Dead", result.In("registry.run").Single().Title);

        var report = await pc.CleanAsync(result.In(CleanArea.Registry));
        Assert.AreEqual(2, report.Removed);
        Assert.IsFalse(pc.KeyExists(RegistryHive.CurrentUser, uninstall + @"\Removed"));
        using (var k = pc.Key(RegistryHive.CurrentUser, run)) Assert.HasCount(4, k.GetValueNames());

        var backup = pc.Backups.List().Single();
        var restored = await pc.Backups.RestoreAsync(backup, backup.Manifest.Items, null, CancellationToken.None);
        Assert.IsEmpty(restored.Problems);
        using var r = pc.Key(RegistryHive.CurrentUser, uninstall + @"\Removed");
        Assert.AreEqual("Removed \"App\"", r.GetValue("DisplayName"));
        Assert.AreEqual(42, r.GetValue("Number"));
        Assert.AreEqual(42L, r.GetValue("Big"));
        CollectionAssert.AreEqual(new byte[] { 1, 2, 255 }, (byte[])r.GetValue("Bytes")!);
        CollectionAssert.AreEqual(new[] { "one", "two" }, (string[])r.GetValue("List")!);
        Assert.AreEqual(RegistryValueKind.ExpandString, r.GetValueKind("Expand"));
        Assert.AreEqual(@"%TEMP%\x", r.GetValue("Expand", null, RegistryValueOptions.DoNotExpandEnvironmentNames));
        using var restoredSub = r.OpenSubKey("Sub");
        Assert.AreEqual("default value", restoredSub!.GetValue(""));
        using var runKey = pc.Key(RegistryHive.CurrentUser, run);
        Assert.AreEqual($"\"{goneExe}\" --tray", runKey.GetValue("Dead"));
    }

    [TestMethod]
    public void PartsOfWindowsAndTheOther32BitFolderAreNotMissing()
    {
        // Seen on a real PC: 32-bit COM entries with %ProgramFiles%, and optional parts of Windows that are not installed.
        using var pc = new Sandbox();
        pc.File_("PROGRAMFILES(X86)", @"Shared\dao360.dll");
        var t = new TargetFinder(pc.Context);
        Assert.IsNull(t.Missing(@"%ProgramFiles%\Shared\dao360.dll"));
        Assert.IsNull(t.Missing(pc.Path_("WINDIR", @"System32\optional.dll")));
        Assert.IsNotNull(t.Missing(@"%ProgramFiles%\Shared\gone.dll"));
    }

    [TestMethod]
    public async Task InstallerFoldersOfInstalledProgramsStay()
    {
        using var pc = new Sandbox();
        pc.File_("PROGRAMFILES", @"Installed App\app.exe");
        string made = pc.Path_("PROGRAMFILES", @"Installed App\made when needed\"), gone = pc.Path_("PROGRAMFILES", @"Removed App\lib\");
        using (var k = pc.Key(RegistryHive.LocalMachine, Cv + @"\Installer\Folders")) { k.SetValue(made, ""); k.SetValue(gone, ""); }
        var found = (await pc.ScanAsync()).In("registry.installer").Cast<RegistryFinding>();
        Assert.AreEqual(gone, found.Single().ValueName);
    }

    [TestMethod]
    public async Task ARegistryEntryWhoseProgramIsBackIsKept()
    {
        using var pc = new Sandbox();
        using (var k = pc.Key(RegistryHive.CurrentUser, Cv + @"\App Paths\app.exe")) k.SetValue("", pc.Path_("PROGRAMFILES", @"App\app.exe"));
        var found = (await pc.ScanAsync()).In("registry.apppaths");
        Assert.HasCount(1, found);
        pc.File_("PROGRAMFILES", @"App\app.exe");
        var report = await pc.CleanAsync(found);
        Assert.AreEqual(0, report.Removed);
        Assert.IsTrue(pc.KeyExists(RegistryHive.CurrentUser, Cv + @"\App Paths\app.exe"));
    }

    [TestMethod]
    public void OnlySingleEntriesInKnownPlacesMayBeRemovedFromTheRegistry()
    {
        static RegistryFinding F(string key, string? value = null) => new()
        {
            CategoryId = "registry.run", Title = "x", Location = "x", Hive = RegistryHive.CurrentUser, SubKey = key, ValueName = value, MissingPath = "x",
        };
        Assert.IsTrue(RegistryScanner.MayRemove(F(Cv + @"\Uninstall\App")));
        Assert.IsTrue(RegistryScanner.MayRemove(F(Cv + @"\Run", "App")));
        Assert.IsFalse(RegistryScanner.MayRemove(F(Cv + @"\Uninstall")));
        Assert.IsFalse(RegistryScanner.MayRemove(F(Cv + @"\Uninstall\")));
        Assert.IsFalse(RegistryScanner.MayRemove(F(Cv + @"\Run")));
        Assert.IsFalse(RegistryScanner.MayRemove(F("Software")));
        Assert.IsFalse(RegistryScanner.MayRemove(F(@"Software\Microsoft", "x")));
    }

    // ------------------------------------------------------------------ finding the target of a command

    [TestMethod]
    [DataRow(@"\Device\HarddiskVolume3", false)]
    [DataRow(@"\Device\Volume{042dcf0d-1a89-3c45-87b7-1a3469d2a54b}", true)]   // Google Drive
    [DataRow(@"\??\C:\Projects", true)]   // SUBST
    public void MadeUpDrivesAreNotDisks(string device, bool expected)
    {
        Assert.AreEqual(expected, LocalDisk.IsVirtual(device));
        Assert.IsTrue(LocalDisk.Is(new DriveInfo(Path.GetPathRoot(Environment.SystemDirectory)!)));
    }

    [TestMethod]
    public void CommandLinesAreUnderstood()
    {
        using var pc = new Sandbox();
        string exe = pc.File_("PROGRAMFILES", @"My App\app.exe"), dir = Path.GetDirectoryName(exe)!;
        var t = new TargetFinder(pc.Context);
        foreach (string alive in (string[])[exe, $"\"{exe}\" /x", exe + " /x \"a b\"", exe + ",-3", $@"%ProgramFiles%\My App\app.exe", Path.Combine(dir, "app") + " -k", @"\??\" + exe])
            Assert.IsNull(t.Missing(alive), alive);
        string gone = Path.Combine(dir, "gone.exe");
        foreach (string dead in (string[])[gone, $"\"{gone}\" /x", gone + " /x:1 \"a b\"", gone + ",0", @"%ProgramFiles%\My App\gone.exe"])
            Assert.AreEqual(gone, t.Missing(dead), ignoreCase: true, dead);
        foreach (string unknown in (string[])["", "app.exe", "rundll32.exe x.dll", @"\\server\x.exe", @"%NOPE%\x.exe", @"C:\Program Files\WindowsApps\x\x.exe", "ms-settings:"])
            Assert.IsNull(t.Missing(unknown), unknown);
    }
}
