using System.Collections.Generic;
using System.Linq;
using osu.Game.Rulesets.Mania.Beatmaps;
using osu.Game.Rulesets.Mania.Mods;
using osu.Game.Rulesets.Mods;
using osu.Game.Rulesets.Scoring.Legacy;
using RealistikOsu.Performance.Beatmaps;

namespace RealistikOsu.Performance.Data
{
    public static class ManiaKeys
    {
        /// <summary>
        /// The key counts that have totals and leaderboards of their own.
        /// </summary>
        public static readonly int[] Ranked = { 4, 7 };

        /// <summary>
        /// The keys a map has in mania without mods, which for a map of another mode is what the game converts it to.
        /// </summary>
        public static int OfMap(BeatmapFile file) =>
            ManiaBeatmapConverter.GetColumnCount(LegacyBeatmapConversionDifficultyInfo.FromBeatmap(file.Working.Beatmap));

        /// <summary>
        /// The keys a play was set with. Only converted maps can be played with another number of keys than their own.
        /// </summary>
        public static int OfPlay(int mapKeys, bool converted, IReadOnlyCollection<Mod> mods)
        {
            if (!converted)
                return mapKeys;

            int keys = mods.OfType<ManiaKeyMod>().FirstOrDefault()?.KeyCount ?? mapKeys;
            return mods.Any(m => m is ManiaModDualStages) ? keys * 2 : keys;
        }
    }
}
