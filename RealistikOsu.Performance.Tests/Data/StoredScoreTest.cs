using NUnit.Framework;
using osu.Game.Rulesets.Scoring;
using RealistikOsu.Performance.Data;

namespace RealistikOsu.Performance.Tests.Data
{
    [TestFixture]
    public class StoredScoreTest
    {
        [Test]
        public void TestComboMarksAreNotHitResults()
        {
            var results = new StoredScore { Statistics = "{\"great\":300,\"ok\":100,\"meh\":50,\"miss\":3,\"geki\":60,\"katu\":20}" }.HitResults();

            Assert.That(results, Has.Count.EqualTo(4));
            Assert.That(results[HitResult.Great], Is.EqualTo(300));
            Assert.That(results[HitResult.Miss], Is.EqualTo(3));
        }

        [Test]
        public void TestCatchNames()
        {
            var results = new StoredScore { Statistics = "{\"great\":300,\"large_tick_hit\":100,\"small_tick_hit\":50,\"small_tick_miss\":20,\"miss\":3}" }.HitResults();

            Assert.That(results[HitResult.LargeTickHit], Is.EqualTo(100));
            Assert.That(results[HitResult.SmallTickHit], Is.EqualTo(50));
            Assert.That(results[HitResult.SmallTickMiss], Is.EqualTo(20));
        }

        [Test]
        public void TestModAcronyms()
        {
            Assert.That(new StoredScore { Mods = "[{\"acronym\":\"HD\"},{\"acronym\":\"DT\"}]" }.ModAcronyms(), Is.EqualTo("HDDT"));
            Assert.That(new StoredScore().ModAcronyms(), Is.Empty);
        }
    }
}
