using System;
using System.IO;
using System.Threading.Tasks;
using NUnit.Framework;
using RealistikOsu.Performance.Beatmaps;
using RealistikOsu.Performance.Calculation;
using RealistikOsu.Performance.Data;

namespace RealistikOsu.Performance.Tests.Data
{
    [TestFixture]
    public class ManiaKeysTest
    {
        private const int key_4 = 1 << 15;
        private const int key_7 = 1 << 18;
        private const int key_coop = 1 << 25;

        private string folder = null!;
        private BeatmapFiles beatmaps = null!;

        [SetUp]
        public void SetUp()
        {
            folder = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(folder);
            beatmaps = new BeatmapFiles(folder, "http://localhost", 1 << 20);
        }

        [TearDown]
        public void TearDown()
        {
            beatmaps.Dispose();
            Directory.Delete(folder, true);
        }

        [Test]
        public async Task TestManiaMapHasItsOwnKeys()
        {
            var file = await beatmaps.GetAsync(TestMap.WriteMania(folder, 1, 50));

            Assert.That(ManiaKeys.OfMap(file), Is.EqualTo(4));
        }

        // A fifth of the map is sliders, from which the game makes 6 keys at up to OD 5 and 7 above.
        [Test]
        public async Task TestConvertedMapHasTheKeysTheGameGivesIt()
        {
            var file = await beatmaps.GetAsync(TestMap.Write(folder, 1));

            Assert.That(ManiaKeys.OfMap(file), Is.EqualTo(7));
        }

        [TestCase(0, 7)]
        [TestCase(key_4, 4)]
        [TestCase(key_4 | key_coop, 8)]
        public void TestKeyModsChangeAConvertedMap(int mods, int expected)
        {
            Assert.That(ManiaKeys.OfPlay(7, true, ModFactory.Create(Rulesets.ById(3), mods, null, null, true)), Is.EqualTo(expected));
        }

        [Test]
        public void TestKeyModsLeaveAManiaMapAlone()
        {
            Assert.That(ManiaKeys.OfPlay(4, false, ModFactory.Create(Rulesets.ById(3), key_7, null, null, true)), Is.EqualTo(4));
        }

        [Test]
        public void TestLazerKeyModsCountToo()
        {
            Assert.That(ManiaKeys.OfPlay(7, true, ModFactory.Create(Rulesets.ById(3), 0, @"[{""acronym"":""4K""}]", null, false)), Is.EqualTo(4));
        }
    }
}
