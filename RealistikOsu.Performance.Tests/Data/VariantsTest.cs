using System;
using System.Linq;
using NUnit.Framework;
using RealistikOsu.Performance.Data;

namespace RealistikOsu.Performance.Tests.Data
{
    [TestFixture]
    public class VariantsTest
    {
        [TestCase(0, 0)]
        [TestCase(1 << 7, 1)]
        [TestCase(1 << 13, 2)]
        [TestCase((1 << 7) | (1 << 13), 1)]
        public void TestVariantOfMods(int mods, int expected)
        {
            Assert.That(Variants.OfMods(mods), Is.EqualTo(expected));
        }

        [TestCase(Client.Stable, 0, "ripple:leaderboard")]
        [TestCase(Client.Stable, 1, "ripple:leaderboard_relax")]
        [TestCase(Client.Stable, 2, "ripple:leaderboard_ap")]
        [TestCase(Client.Lazer, 0, "ripple:leaderboard_lazer")]
        [TestCase(Client.Lazer, 1, "ripple:leaderboard_lazer_relax")]
        [TestCase(Client.Lazer, 2, "ripple:leaderboard_lazer_ap")]
        [TestCase(Client.Overall, 0, "ripple:leaderboard_all")]
        [TestCase(Client.Overall, 1, "ripple:leaderboard_all_relax")]
        [TestCase(Client.Overall, 2, "ripple:leaderboard_all_ap")]
        public void TestLeaderboardKey(Client client, int variant, string board)
        {
            Assert.That(Variants.LeaderboardKey(client, variant), Is.EqualTo(board));
        }

        // The numbers are what user_stats stores and the other services read.
        [Test]
        public void TestClientNumbers()
        {
            Assert.That(new[] { (int)Client.Stable, (int)Client.Lazer, (int)Client.Overall }, Is.EqualTo(new[] { 0, 1, 2 }));
        }

        [Test]
        public void TestOnlyKnownTablesReachSql()
        {
            Assert.That(Variants.RxOfScoresTable("scores_ap"), Is.EqualTo(2));
            Assert.Throws<ArgumentException>(() => Variants.RxOfScoresTable("scores; DROP TABLE users"));
            Assert.Throws<ArgumentException>(() => Variants.RxOfScoresTable("lazer_scores"));
        }

        [Test]
        public void TestAllLeaderboardsCoverEveryClientVariantModeAndCountry()
        {
            var boards = Variants.AllLeaderboards("PL").ToList();

            Assert.That(boards, Has.Count.EqualTo(84));
            Assert.That(boards, Is.Unique);
            Assert.That(boards, Does.Contain("ripple:leaderboard:std"));
            Assert.That(boards, Does.Contain("ripple:leaderboard_lazer_relax:std:pl"));
            Assert.That(boards, Does.Contain("ripple:leaderboard_all_ap:mania:pl"));
            Assert.That(boards, Does.Contain("ripple:leaderboard_all:mania_4k"));
            Assert.That(boards, Does.Contain("ripple:leaderboard:mania_7k:pl"));
        }
    }
}
