using Jettison.Core.Tweaks;
using Microsoft.Win32;

namespace Jettison.Core.Tests;

[TestClass]
public class TweakTests
{
    private const RegistryHive User = RegistryHive.CurrentUser;
    private const string Advanced = @"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced";

    private static Tweak Get(string id) => TweakCatalog.All.Single(t => t.Id == id);
    private static TweakManager Manager(Sandbox pc) => new(pc.Context, pc.Data.Folder);
    private static List<object?> Read(TweakManager m, Tweak t) => [.. t.Values.Select(m.Current)];

    [TestMethod]
    public void EveryTweak_ComesBackExactly_OnAnEmptyPcAndWithOwnValues()
    {
        foreach (bool filled in new[] { false, true })
        {
            using var pc = new Sandbox();
            var manager = Manager(pc);
            foreach (var tweak in TweakCatalog.All)
            {
                if (filled)
                    foreach (var v in tweak.Values)
                    {
                        using var k = pc.Key(v.Hive, v.Key);
                        k.SetValue(v.Name, v.On is int ? 77 : "mine");
                    }
                var before = Read(manager, tweak);
                Assert.AreEqual(TweakState.Off, manager.State(tweak), tweak.Id);
                manager.Apply(tweak);
                Assert.AreEqual(TweakState.On, manager.State(tweak), tweak.Id);
                manager.Undo(tweak);
                CollectionAssert.AreEqual(before, Read(manager, tweak), tweak.Id);
                if (!filled)
                    foreach (var v in tweak.Values) Assert.IsFalse(pc.KeyExists(v.Hive, v.Key), $"{tweak.Id} leaves {v.Key}");
            }
            Assert.IsEmpty(manager.Saved());
        }
    }

    [TestMethod]
    public void Catalog_IsConsistent()
    {
        Assert.AreEqual(TweakCatalog.All.Count, TweakCatalog.All.Select(t => t.Id).Distinct().Count());
        // Two tweaks that share a value would undo each other.
        var values = TweakCatalog.All.SelectMany(t => t.Values).Select(v => $@"{v.KeyName}\{v.Name}".ToUpperInvariant()).ToList();
        Assert.AreEqual(values.Count, values.Distinct().Count());
        foreach (var v in TweakCatalog.All.SelectMany(t => t.Values))
        {
            Assert.IsTrue(v.On is int or string && v.Default is null or int or string, v.Name);
            Assert.AreNotEqual(v.On, v.Default, v.Name);
        }
        Assert.IsTrue(Get("start.web").NeedsAdmin, "policies of the user need an administrator");
        Assert.IsFalse(Get("explorer.extensions").NeedsAdmin);
    }

    [TestMethod]
    public void SetByAnotherProgram_GetsTheDefaultOfWindows()
    {
        using var pc = new Sandbox();
        var manager = Manager(pc);
        using (var k = pc.Key(User, Advanced)) k.SetValue("HideFileExt", 0);
        var menu = Get("explorer.menu");
        foreach (var v in menu.Values) { using var k = pc.Key(v.Hive, v.Key); k.SetValue("", ""); }

        manager.Undo(Get("explorer.extensions"));
        manager.Undo(menu);
        Assert.AreEqual(1, manager.Current(Get("explorer.extensions").Values[0]));
        // The key alone already changes the menu, so it has to go too.
        Assert.IsFalse(pc.KeyExists(User, @"Software\Classes\CLSID\{86ca1aa0-34aa-4e8b-a509-50c905bae2a2}"));
        Assert.IsTrue(pc.KeyExists(User, @"Software\Classes\CLSID"));
    }

    [TestMethod]
    public void PartlySet_KeepsTheChoiceOfTheUser()
    {
        using var pc = new Sandbox();
        var manager = Manager(pc);
        var tips = Get("ads.tips");
        using (var k = pc.Key(tips.Values[0].Hive, tips.Values[0].Key)) k.SetValue(tips.Values[0].Name, tips.Values[0].On);
        Assert.AreEqual(TweakState.Partly, manager.State(tips));
        manager.Apply(tips);
        manager.Undo(tips);
        Assert.AreEqual(TweakState.Partly, manager.State(tips));
        Assert.AreEqual(tips.Values[0].On, manager.Current(tips.Values[0]));
        Assert.IsNull(manager.Current(tips.Values[1]));
    }

    [TestMethod]
    public void ChangedAfterwards_Stays()
    {
        using var pc = new Sandbox();
        var manager = Manager(pc);
        var search = Get("taskbar.search");
        manager.Apply(search);
        using (var k = pc.Key(User, search.Values[0].Key)) k.SetValue(search.Values[0].Name, 1);
        manager.Undo(search);
        Assert.AreEqual(1, manager.Current(search.Values[0]));
        Assert.IsEmpty(manager.Saved());
    }

    [TestMethod]
    public void AnotherValueInANewKey_KeepsTheKey()
    {
        using var pc = new Sandbox();
        var manager = Manager(pc);
        var delay = Get("system.startupdelay");
        manager.Apply(delay);
        using (var k = pc.Key(User, delay.Values[0].Key)) k.SetValue("Other", 1);
        manager.Undo(delay);
        using var left = pc.Context.OpenKey(User, delay.Values[0].Key);
        CollectionAssert.AreEqual(new[] { "Other" }, left!.GetValueNames());
    }

    [TestMethod]
    public void UnexpectedType_ChangesNothing()
    {
        using var pc = new Sandbox();
        var manager = Manager(pc);
        var typing = Get("privacy.typing");
        var last = typing.Values[^1];
        using (var k = pc.Key(last.Hive, last.Key)) k.SetValue(last.Name, new byte[] { 1 });
        Assert.ThrowsExactly<IOException>(() => manager.Apply(typing));
        Assert.AreEqual(TweakState.Off, manager.State(typing));
        Assert.IsEmpty(manager.Saved());
    }

    [TestMethod]
    public void WriteRefused_PutsBackWhatWasDone()
    {
        using var pc = new Sandbox();
        var manager = Manager(pc);
        var diagnostics = Get("privacy.diagnostics");
        var last = diagnostics.Values[^1];
        using (var k = pc.Key(last.Hive, last.Key))
        {
            var rights = k.GetAccessControl();
            var me = System.Security.Principal.WindowsIdentity.GetCurrent().User!;
            var deny = new System.Security.AccessControl.RegistryAccessRule(me, System.Security.AccessControl.RegistryRights.SetValue, System.Security.AccessControl.AccessControlType.Deny);
            rights.AddAccessRule(deny);
            k.SetAccessControl(rights);
            try
            {
                Assert.ThrowsExactly<IOException>(() => manager.Apply(diagnostics));
                Assert.AreEqual(TweakState.Off, manager.State(diagnostics));
                Assert.IsEmpty(manager.Saved());
            }
            finally
            {
                rights.RemoveAccessRule(deny);
                k.SetAccessControl(rights);
            }
        }
    }

    [TestMethod]
    public void DamagedFile_StopsTheChange()
    {
        using var pc = new Sandbox();
        Directory.CreateDirectory(pc.Data.Folder);
        File.WriteAllText(Path.Combine(pc.Data.Folder, "tweaks.json"), "{ damaged");
        var manager = Manager(pc);
        Assert.ThrowsExactly<IOException>(() => manager.Apply(Get("explorer.hidden")));
        Assert.AreEqual(TweakState.Off, manager.State(Get("explorer.hidden")));
    }
}
