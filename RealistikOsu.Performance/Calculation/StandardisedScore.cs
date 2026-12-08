using System;
using System.Collections.Generic;
using System.Linq;
using osu.Game.Database;
using osu.Game.Rulesets;
using osu.Game.Rulesets.Mods;
using osu.Game.Rulesets.Osu.Mods;
using osu.Game.Rulesets.Scoring;
using osu.Game.Rulesets.Scoring.Legacy;
using osu.Game.Scoring;
using osu.Game.Scoring.Legacy;
using RealistikOsu.Performance.Beatmaps;

namespace RealistikOsu.Performance.Calculation
{
    public static class StandardisedScore
    {
        /// <summary>
        /// Converts a stable (ScoreV1) total score to lazer's scoring with osu!'s own converter, so the two can be compared.
        /// </summary>
        /// <param name="mods">The play's mods, Classic among them.</param>
        /// <param name="statistics">The hit counts stable stores.</param>
        public static long FromStable(BeatmapFile file, Ruleset ruleset, Mod[] mods, Dictionary<HitResult, int> statistics, int maxCombo, long totalScore)
        {
            // Stable adds no combo score under Relax and Autopilot, and the converter makes nonsense of the 0x multiplier
            // it has for them. The play is converted without them and then given lazer's multiplier for them.
            var automation = mods.Where(m => m is ModRelax or OsuModAutopilot).ToArray();
            mods = mods.Except(automation).ToArray();

            var difficulty = LegacyBeatmapConversionDifficultyInfo.FromBeatmap(file.Working.Beatmap);
            double multiplier = ruleset.CreateScoreMultiplierCalculator(new ScoreMultiplierContext(difficulty)).CalculateFor(automation);

            // A ScoreV2 play is already out of a million.
            if (mods.Any(m => m is ModScoreV2))
                return (long)Math.Round(totalScore * multiplier);

            var score = new ScoreInfo(file.Working.BeatmapInfo, ruleset.RulesetInfo)
            {
                Mods = mods,
                MaxCombo = maxCombo,
                Statistics = statistics,
                LegacyTotalScore = totalScore,
            };

            // Done before the score is marked legacy, which would add a difficulty calculation the converter has no use for.
            LegacyScoreDecoder.PopulateMaximumStatistics(score, file.Working);
            score.IsLegacyScore = true;

            // Playing through the map is the costly part, and the same for every score with these mods.
            var attributes = file.LegacyAttributes.GetOrAdd($"{ruleset.RulesetInfo.OnlineID}:{DifficultyCache.ModKey(mods)}", _ =>
                ((ILegacyRuleset)ruleset).CreateLegacyScoreSimulator().Simulate(file.Working, file.Working.GetPlayableBeatmap(ruleset.RulesetInfo, mods)));

            StandardisedScoreMigrationTools.UpdateFromLegacy(score, ruleset, difficulty, attributes);

            return (long)Math.Round(score.TotalScore * multiplier);
        }
    }
}
