using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using osu.Game.Beatmaps;
using osu.Game.Database;
using osu.Game.Rulesets;
using osu.Game.Rulesets.Mods;
using osu.Game.Rulesets.Objects;
using osu.Game.Rulesets.Difficulty;
using osu.Game.Rulesets.Osu.Objects;
using osu.Game.Rulesets.Scoring;
using osu.Game.Rulesets.Osu.Scoring;
using osu.Game.Scoring;
using RealistikOsu.Performance.Beatmaps;

namespace RealistikOsu.Performance.Calculation
{
    public sealed class PlayCalculator
    {
        private readonly BeatmapFiles beatmaps;
        private readonly DifficultyCache difficulty;

        public PlayCalculator(BeatmapFiles beatmaps, DifficultyCache difficulty)
        {
            this.beatmaps = beatmaps;
            this.difficulty = difficulty;
        }

        public async Task<PlayResult> CalculateAsync(PlayInput input)
        {
            var ruleset = Rulesets.ById(input.RulesetId);
            var file = await beatmaps.GetAsync(input.BeatmapId, input.BeatmapMd5).ConfigureAwait(false);

            var working = file.Working;
            DifficultyAttributes attributes;

            if (input.Unfinished)
            {
                double? reached = ReachedPart.LastStartTime(working.GetPlayableBeatmap(ruleset.RulesetInfo, input.Mods), input);

                if (reached == null)
                    return PlayResult.ZERO;

                working = new PartialWorkingBeatmap(file.Working.Beatmap, reached.Value);

                // Hardly two plays stop at the same object, so these attributes aren't worth caching.
                attributes = await Task.Run(() => ruleset.CreateDifficultyCalculator(working).Calculate(input.Mods)).ConfigureAwait(false);
            }
            else if (input.PassedObjects is { } passed)
                attributes = await Task.Run(() => difficultyAtObject(ruleset.CreateDifficultyCalculator(file.Working), input.Mods, passed)).ConfigureAwait(false);
            else
                attributes = await difficulty.GetAsync(file, ruleset, input.Mods).ConfigureAwait(false);

            // WindUp, WindDown and Adaptive Speed take their rate from the map they were applied to, so it can't be reused.
            bool reusable = !input.Unfinished && !input.Mods.Any(m => m is ModTimeRamp or ModAdaptiveSpeed);

            string conversionKey = $"{input.RulesetId}:{DifficultyCache.ModKey(input.Mods)}";

            if (!reusable || !file.Conversions.TryGetValue(conversionKey, out var converted))
            {
                converted = convert(ruleset, working, input.Mods);

                if (reusable)
                {
                    // The calculate endpoint takes any mod settings, so there is no end to the keys one map can collect.
                    if (file.Conversions.Count >= 64)
                        file.Conversions.Clear();

                    file.Conversions[conversionKey] = converted;
                }
            }

            var maximum = converted.MaximumStatistics;
            var statistics = input.Statistics != null
                ? HitStatistics.Complete(input.Statistics, maximum)
                : HitStatistics.FromAccuracy(input.RulesetId, maximum, input.Accuracy, input.Misses, input.PassedObjects);

            // Only osu! is held to this, as converted maps can differ from stable by a few objects.
            if (input.RulesetId == 0)
            {
                int judged = new[] { HitResult.Great, HitResult.Ok, HitResult.Meh, HitResult.Miss }.Sum(r => statistics.GetValueOrDefault(r));

                if (judged > maximum[HitResult.Great])
                    throw new InvalidOperationException($"A play of beatmap {input.BeatmapId} has {judged} judgements but the map has {maximum[HitResult.Great]} objects.");
            }

            var score = new ScoreInfo(working.BeatmapInfo, ruleset.RulesetInfo)
            {
                Mods = input.Mods,
                MaxCombo = input.MaxCombo,
                Statistics = statistics,
                MaximumStatistics = maximum,
                Passed = true,
            };

            score.Accuracy = StandardisedScoreMigrationTools.ComputeAccuracy(score, ruleset.CreateScoreProcessor());

            var performance = ruleset.CreatePerformanceCalculator()?.Calculate(score, attributes);

            if (performance == null)
                return PlayResult.ZERO;

            return new PlayResult(
                finite(attributes.StarRating),
                finite(performance.Total),
                approachRate(input.RulesetId, converted.Difficulty, input.Mods),
                overallDifficulty(input.RulesetId, converted.Difficulty, input.Mods),
                attributes.MaxCombo);
        }

        private static ConvertedMap convert(Ruleset ruleset, WorkingBeatmap working, Mod[] mods)
        {
            var playable = working.GetPlayableBeatmap(ruleset.RulesetInfo, mods);
            var processor = ruleset.CreateScoreProcessor();
            processor.ApplyBeatmap(playable);

            return new ConvertedMap(processor.MaximumStatistics, playable.Difficulty);
        }

        private static DifficultyAttributes difficultyAtObject(DifficultyCalculator calculator, osu.Game.Rulesets.Mods.Mod[] mods, int passedObjects)
        {
            var timed = calculator.CalculateTimed(mods);

            if (timed.Count == 0)
                return calculator.Calculate(mods);

            return timed[Math.Clamp(passedObjects, 1, timed.Count) - 1].Attributes;
        }

        private static double approachRate(int rulesetId, IBeatmapDifficultyInfo difficulty, Mod[] mods)
        {
            if (rulesetId is not (0 or 2))
                return 0;

            double rate = osu.Game.Utils.ModUtils.CalculateRateWithMods(mods);
            double ar = withMods(difficulty, mods).ApproachRate;

            double preempt = IBeatmapDifficultyInfo.DifficultyRange(ar, OsuHitObject.PREEMPT_MAX, OsuHitObject.PREEMPT_MID, OsuHitObject.PREEMPT_MIN) / rate;
            return IBeatmapDifficultyInfo.InverseDifficultyRange(preempt, OsuHitObject.PREEMPT_MAX, OsuHitObject.PREEMPT_MID, OsuHitObject.PREEMPT_MIN);
        }

        private static double overallDifficulty(int rulesetId, IBeatmapDifficultyInfo difficulty, Mod[] mods)
        {
            if (rulesetId != 0)
                return 0;

            double rate = osu.Game.Utils.ModUtils.CalculateRateWithMods(mods);

            var hitWindows = new OsuHitWindows();
            hitWindows.SetDifficulty(withMods(difficulty, mods).OverallDifficulty);

            return (79.5 - hitWindows.WindowFor(HitResult.Great) / rate) / 6;
        }

        private static BeatmapDifficulty withMods(IBeatmapDifficultyInfo difficulty, Mod[] mods)
        {
            var adjusted = new BeatmapDifficulty(difficulty);

            foreach (var mod in mods.OfType<IApplicableToDifficulty>())
                mod.ApplyToDifficulty(adjusted);

            return adjusted;
        }

        private static double finite(double value) => double.IsFinite(value) ? value : 0;
    }
}
