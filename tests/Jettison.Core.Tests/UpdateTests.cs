using Jettison.Core.Updates;

namespace Jettison.Core.Tests;

[TestClass]
public class UpdateTests
{
    private const string Text = "# Changelog\r\n\r\n## [Unreleased]\r\n\r\n- Later\r\n\r\n## [0.2.0] - 2027-01-02\r\n\r\n- Two\r\n\r\n## [0.1.1]\r\n\r\n- One\r\n\r\n## [0.1.0] - 2026-12-14\r\n\r\nFirst\r\n";

    [TestMethod]
    public void OnlyNewerChangesAreShown()
    {
        var entries = Changelog.Parse(Text);
        Assert.HasCount(3, entries);
        Assert.AreEqual("- Two", entries[0].Text);
        CollectionAssert.AreEqual(new[] { new Version(0, 2, 0), new Version(0, 1, 1) },
            Changelog.Between(entries, new Version(0, 1, 0), new Version(0, 2, 0)).Select(e => e.Version).ToArray());
    }

    [TestMethod]
    public void TheReleaseAndItsSetupAreRead()
    {
        var release = UpdateClient.Parse("""
            { "tag_name": "v0.2.0", "assets": [ { "name": "other.zip", "browser_download_url": "https://x/1" },
              { "name": "JettisonSetup.exe", "browser_download_url": "https://x/2" } ] }
            """);
        Assert.AreEqual(new Version(0, 2, 0), release.Version);
        Assert.AreEqual("https://x/2", release.SetupUrl);
        Assert.IsNull(UpdateClient.Parse("""{ "tag_name": "v1.0.0", "assets": [] }""").SetupUrl);
    }

    [TestMethod]
    public void OtherSignedProgramsAreNotAccepted()
    {
        Assert.IsFalse(CodeSignature.IsOurs(Path.Combine(Environment.SystemDirectory, "reg.exe")));
        Assert.IsFalse(CodeSignature.IsOurs(typeof(UpdateTests).Assembly.Location));
    }
}
