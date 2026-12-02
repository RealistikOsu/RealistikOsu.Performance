using System.Collections;
using System.Collections.Generic;
using System.Threading;
using osu.Game.Beatmaps;
using osu.Game.Rulesets;
using osu.Game.Rulesets.Mods;

namespace RealistikOsu.Performance.Beatmaps
{
    /// <summary>
    /// A map cut off after the object that starts at a given time. The whole map is converted first, so a converted map
    /// keeps the layout the player had.
    /// </summary>
    internal sealed class PartialWorkingBeatmap : FlatWorkingBeatmap
    {
        private readonly double lastStartTime;

        public PartialWorkingBeatmap(IBeatmap beatmap, double lastStartTime)
            : base(beatmap)
        {
            this.lastStartTime = lastStartTime;
        }

        public override IBeatmap GetPlayableBeatmap(IRulesetInfo ruleset, IReadOnlyList<Mod> mods, CancellationToken token)
        {
            var playable = base.GetPlayableBeatmap(ruleset, mods, token);

            // A conversion makes a list of its own, so cutting it leaves the parsed map whole.
            var objects = (IList)playable.HitObjects;

            while (objects.Count > 0 && playable.HitObjects[^1].StartTime > lastStartTime)
                objects.RemoveAt(objects.Count - 1);

            return playable;
        }
    }
}
