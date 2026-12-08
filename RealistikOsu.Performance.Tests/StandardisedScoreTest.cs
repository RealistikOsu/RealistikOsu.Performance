using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using NUnit.Framework;
using osu.Game.Rulesets;
using osu.Game.Rulesets.Scoring;
using osu.Game.Rulesets.Scoring.Legacy;
using RealistikOsu.Performance.Beatmaps;
using RealistikOsu.Performance.Calculation;

namespace RealistikOsu.Performance.Tests
{
    [TestFixture]
    public class StandardisedScoreTest
    {
        private const int relax = 1 << 7;
        private const int autopilot = 1 << 13;

        private string folder = null!;
        private BeatmapFiles beatmaps = null!;

        [SetUp]
        public void SetUp()
        {
            folder = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(folder);
            TestMap.Write(folder, 1);

            beatmaps = new BeatmapFiles(folder, "http://localhost:1", 1 << 20);
        }

        [TearDown]
        public void TearDown()
        {
            beatmaps.Dispose();
            Directory.Delete(folder, true);
        }

        // A perfect nomod play is a million, less Classic's own multiplier, which only osu! has one for.
        [TestCase(0, 985_000)]
        [TestCase(1, 1_000_000)]
        [TestCase(2, 1_000_000)]
        [TestCase(3, 1_000_000)]
        public async Task TestPerfectPlay(int ruleset, long expected)
        {
            long score = await convert(ruleset, 0, max => max.AccuracyScore + max.ComboScore);

            Assert.That(score, Is.EqualTo(expected).Within(expected / 100));
        }

        [Test]
        public async Task TestShorterComboIsWorthLess()
        {
            long full = await convert(0, 0, max => max.AccuracyScore + max.ComboScore);
            long broken = await convert(0, 0, max => max.AccuracyScore + max.ComboScore / 2, comboShare: 0.5);

            Assert.That(broken, Is.LessThan(full).And.GreaterThan(full / 2));
        }

        // Stable counts only the hits themselves under these, and lazer gives them a tenth.
        [TestCase(relax)]
        [TestCase(autopilot)]
        public async Task TestAutomationFullComboWithoutComboScore(int mods)
        {
            long score = await convert(0, mods, max => max.AccuracyScore);

            Assert.That(score, Is.EqualTo(98_500));
        }

        private async Task<long> convert(int rulesetId, int bits, Func<LegacyScoreAttributes, long> total, double comboShare = 1)
        {
            var file = await beatmaps.GetAsync(1);
            var ruleset = Rulesets.ById(rulesetId);
            var mods = ModFactory.Create(ruleset, bits, null, null, true);
            var playable = file.Working.GetPlayableBeatmap(ruleset.RulesetInfo, mods);

            var attributes = ((ILegacyRuleset)ruleset).CreateLegacyScoreSimulator().Simulate(file.Working, playable);

            var processor = ruleset.CreateScoreProcessor();
            processor.ApplyBeatmap(playable);

            // The counters stable stores, all of them hit.
            HitResult[] stored = rulesetId switch
            {
                2 => new[] { HitResult.Great, HitResult.LargeTickHit, HitResult.SmallTickHit },
                3 => new[] { HitResult.Perfect },
                _ => new[] { HitResult.Great },
            };
            var statistics = stored.ToDictionary(r => r, r => processor.MaximumStatistics.GetValueOrDefault(r));

            return StandardisedScore.FromStable(file, ruleset, mods, statistics, (int)(attributes.MaxCombo * comboShare), total(attributes));
        }
    }
}
