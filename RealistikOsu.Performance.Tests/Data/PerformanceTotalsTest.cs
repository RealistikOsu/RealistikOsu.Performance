using NUnit.Framework;
using RealistikOsu.Performance.Data;

namespace RealistikOsu.Performance.Tests.Data
{
    [TestFixture]
    public class PerformanceTotalsTest
    {
        [Test]
        public void TestNoPlaysIsNothing()
        {
            Assert.That(PerformanceTotals.Weighted(new double[0], 0), Is.EqualTo(0));
        }

        [Test]
        public void TestPlaysAreWeightedAndGetTheBonus()
        {
            // 100 + 50 * 0.95 = 147.5, plus 416.6667 * (1 - 0.995^2) = 4.156
            Assert.That(PerformanceTotals.Weighted(new double[] { 100, 50 }, 2), Is.EqualTo(152));
        }

        [Test]
        public void TestBonusCountsEveryPlayNotOnlyTheTopOnes()
        {
            Assert.That(PerformanceTotals.Weighted(new double[] { 100 }, 1000), Is.EqualTo(100 + (int)System.Math.Round(416.6667 * (1 - System.Math.Pow(0.995, 1000)))));
        }

        [Test]
        public void TestAccuracyWithoutPlaysIsNothing()
        {
            Assert.That(PerformanceTotals.Accuracy(new double[0]), Is.EqualTo(0f));
        }

        [Test]
        public void TestAccuracyIsWeightedByPlace()
        {
            // (100 + 90 * 0.95) / (20 * (1 - 0.95^2))
            Assert.That(PerformanceTotals.Accuracy(new double[] { 100, 90 }), Is.EqualTo(95.128).Within(0.001));
        }

        [Test]
        public void TestLazerWithoutPlaysIsNothing()
        {
            Assert.That(PerformanceTotals.Lazer(new (double, double)[0]), Is.EqualTo((0, 0f)));
        }

        [Test]
        public void TestLazerPpAndAccuracy()
        {
            var (pp, accuracy) = PerformanceTotals.Lazer(new[] { (200.0, 1.0), (100.0, 0.9) });

            // 200 + 100 * 0.95 = 295, plus 416.6667 * (1 - 0.995^2) = 4.156
            Assert.That(pp, Is.EqualTo(299));

            // (100 + 90 * 0.95) / (20 * (1 - 0.95^2))
            Assert.That(accuracy, Is.EqualTo(95.128).Within(0.001));
        }

        private static ManiaPlay play(Client client, string md5, double pp, int mapKeys = 4, bool converted = false, string? mods = null, int bits = 0) => new ManiaPlay
        {
            Client = client,
            BeatmapMd5 = md5,
            Pp = pp,
            Accuracy = 98,
            MapKeys = mapKeys,
            Converted = converted,
            Mods = bits,
            ModsJson = mods,
        };

        [Test]
        public void TestKeyTotalsMatchStableManiaWhenEveryPlayHasThoseKeys()
        {
            var plays = new[] { play(Client.Stable, "a", 100), play(Client.Stable, "b", 50), play(Client.Stable, "c", 0) };

            var (pp, accuracy) = PerformanceTotals.OfKeys(plays, Client.Stable, 4);

            Assert.That(pp, Is.EqualTo(PerformanceTotals.Weighted(new double[] { 100, 50, 0 }, 3)));
            Assert.That(accuracy, Is.EqualTo(98).Within(0.001));
        }

        [Test]
        public void TestKeyTotalsLeaveOutOtherKeys()
        {
            var plays = new[] { play(Client.Stable, "a", 100), play(Client.Stable, "b", 900, mapKeys: 7), play(Client.Stable, "c", 800, mapKeys: 6) };

            Assert.That(PerformanceTotals.OfKeys(plays, Client.Stable, 4).Pp, Is.EqualTo(PerformanceTotals.Weighted(new double[] { 100 }, 1)));
            Assert.That(PerformanceTotals.OfKeys(plays, Client.Stable, 7).Pp, Is.EqualTo(PerformanceTotals.Weighted(new double[] { 900 }, 1)));
        }

        [Test]
        public void TestConvertedMapCountsForTheKeysItWasPlayedWith()
        {
            var plays = new[] { play(Client.Stable, "a", 100, 7, true, bits: 1 << 15), play(Client.Lazer, "b", 100, 7, true, @"[{""acronym"":""4K""}]") };

            Assert.That(PerformanceTotals.OfKeys(plays, Client.Overall, 4).Pp, Is.EqualTo(PerformanceTotals.Lazer(new[] { (100.0, 0.98), (100.0, 0.98) }).Pp));
            Assert.That(PerformanceTotals.OfKeys(plays, Client.Overall, 7), Is.EqualTo((0, 0f)));
        }

        [Test]
        public void TestLazerAndOverallTakeOnePlayPerMap()
        {
            var plays = new[] { play(Client.Stable, "a", 120), play(Client.Lazer, "a", 100), play(Client.Lazer, "a", 80) };

            Assert.That(PerformanceTotals.OfKeys(plays, Client.Lazer, 4).Pp, Is.EqualTo(PerformanceTotals.Lazer(new[] { (100.0, 0.98) }).Pp));
            Assert.That(PerformanceTotals.OfKeys(plays, Client.Overall, 4).Pp, Is.EqualTo(PerformanceTotals.Lazer(new[] { (120.0, 0.98) }).Pp));
        }

        [Test]
        public void TestPlaysOnMapsWithUnknownKeysAreLeftOut()
        {
            var unknown = play(Client.Stable, "a", 100);
            unknown.MapKeys = null;

            Assert.That(PerformanceTotals.OfKeys(new[] { unknown }, Client.Stable, 4), Is.EqualTo((0, 0f)));
        }
    }
}
