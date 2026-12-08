using System.Collections.Generic;
using osu.Game.Beatmaps;
using osu.Game.Rulesets.Scoring;

namespace RealistikOsu.Performance.Beatmaps
{
    /// <summary>
    /// What rating a play needs of a map converted to a ruleset with some mods.
    /// </summary>
    public sealed record ConvertedMap(Dictionary<HitResult, int> MaximumStatistics, IBeatmapDifficultyInfo Difficulty);
}
