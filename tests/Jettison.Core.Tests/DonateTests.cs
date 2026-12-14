using Jettison.Core.Config;

namespace Jettison.Core.Tests;

[TestClass]
public class DonateTests
{
    [TestMethod]
    public void DonatePrompt_FollowsTheSchedule()
    {
        string file = Path.Combine(Path.GetTempPath(), $"jettison-donate-{Guid.NewGuid():N}.json");
        try
        {
            const double day = 86400, t0 = 1_800_000_000;
            var prompt = new DonatePrompt(file);
            Assert.IsFalse(prompt.ShouldShow(t0), "never on first use");
            Assert.IsFalse(prompt.ShouldShow(t0 + 13 * day));
            Assert.IsTrue(prompt.ShouldShow(t0 + 14 * day));

            // "Maybe later" waits 30, then 60, then 90 days, and stays at 90.
            double t = t0 + 14 * day;
            foreach (int wait in new[] { 30, 60, 90, 90 })
            {
                prompt.Answer(DonateAnswer.Later, t);
                Assert.IsFalse(prompt.ShouldShow(t + (wait - 1) * day), $"{wait} days");
                Assert.IsTrue(prompt.ShouldShow(t + wait * day), $"{wait} days");
                t += wait * day;
            }

            prompt.Answer(DonateAnswer.Never, t);
            Assert.IsFalse(prompt.ShouldShow(t + 1000 * day));

            File.WriteAllText(file, "not json");   // damaged state starts the clock again
            Assert.IsFalse(prompt.ShouldShow(t));
            Assert.IsTrue(prompt.ShouldShow(t + 14 * day));
        }
        finally { File.Delete(file); }
    }
}
