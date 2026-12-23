using System;
using NUnit.Framework;
using RealistikOsu.Performance.Data;

namespace RealistikOsu.Performance.Tests.Data
{
    [TestFixture]
    public class BoardPlayerTest
    {
        private static readonly DateTimeOffset now = DateTimeOffset.FromUnixTimeSeconds(1_800_000_000);

        [TestCase(0, false)]
        [TestCase(60, false)]
        [TestCase(61, true)]
        public void TestInactiveAfterSixtyDays(int days, bool inactive)
        {
            var player = new BoardPlayer { Privileges = 3, LatestActivity = now.AddDays(-days).ToUnixTimeSeconds() };

            Assert.That(player.IsInactive(now), Is.EqualTo(inactive));
        }

        // The cron leaves them on the boards too.
        [Test]
        public void TestPlayersWhoNeverLoggedInAreNotInactive()
        {
            Assert.That(new BoardPlayer { Privileges = 3 | (1 << 20) }.IsInactive(now), Is.False);
        }

        [TestCase(3, false)]
        [TestCase(2, true)]
        public void TestRestricted(long privileges, bool restricted)
        {
            Assert.That(new BoardPlayer { Privileges = privileges }.IsRestricted, Is.EqualTo(restricted));
        }
    }
}
