using System;
using System.Collections.Generic;
using System.Linq;
using RealistikOsu.Performance.Calculation;

namespace RealistikOsu.Performance.Data
{
    public static class PerformanceTotals
    {
        /// <summary>
        /// A stable player's pp: their best plays weighted by 0.95 per place, plus a bonus for how many ranked plays they have.
        /// </summary>
        /// <param name="pp">The top plays, best first.</param>
        /// <param name="scoreCount">All the player's best ranked plays, not only the ones given.</param>
        public static int Weighted(IReadOnlyList<double> pp, int scoreCount)
        {
            float total = 0;

            for (int i = 0; i < pp.Count; i++)
                total += (float)pp[i] * MathF.Pow(0.95f, i);

            total += 416.6667f * (1 - MathF.Pow(0.995f, scoreCount));

            return (int)MathF.Round(total, MidpointRounding.AwayFromZero);
        }

        /// <summary>
        /// A stable player's accuracy: that of their best plays, weighted by 0.95 per place.
        /// </summary>
        /// <param name="accuracy">The top plays' accuracy in percent, best pp first.</param>
        public static float Accuracy(IReadOnlyList<double> accuracy)
        {
            if (accuracy.Count == 0)
                return 0;

            float total = 0;

            for (int i = 0; i < accuracy.Count; i++)
                total += (float)accuracy[i] * MathF.Pow(0.95f, i);

            return total / (20 * (1 - MathF.Pow(0.95f, accuracy.Count)));
        }

        /// <summary>
        /// A lazer player's pp and accuracy over their best 100 plays of the variant.
        /// </summary>
        /// <param name="plays">Every best play of the variant, best first, with accuracy as a fraction.</param>
        public static (int Pp, float Accuracy) Lazer(IReadOnlyList<(double Pp, double Accuracy)> plays)
        {
            if (plays.Count == 0)
                return (0, 0);

            float weightedPp = 0;
            float weightedAccuracy = 0;

            int top = Math.Min(plays.Count, 100);

            for (int i = 0; i < top; i++)
            {
                float weight = MathF.Pow(0.95f, i);
                weightedPp += (float)plays[i].Pp * weight;
                weightedAccuracy += (float)plays[i].Accuracy * 100 * weight;
            }

            float bonus = 416.6667f * (1 - MathF.Pow(0.995f, plays.Count));
            float accuracy = weightedAccuracy / (20 * (1 - MathF.Pow(0.95f, top)));

            return ((int)MathF.Round(weightedPp + bonus, MidpointRounding.AwayFromZero), accuracy);
        }

        /// <summary>
        /// A player's pp and accuracy in percent over the plays they set with one number of keys, by the rules their mania
        /// totals on that client go by.
        /// </summary>
        /// <param name="plays">Every play that counts towards the player's mania totals, on either client.</param>
        public static (int Pp, float Accuracy) OfKeys(IEnumerable<ManiaPlay> plays, Client client, int keys)
        {
            // Stable stores a single best play per map, and one that gives no pp still counts towards the bonus there.
            if (client == Client.Stable)
            {
                var stable = bestFirst(plays.Where(p => p.Client == Client.Stable), keys);
                var top = stable.Take(100).ToList();

                return (Weighted(top.Select(p => p.Pp).ToList(), stable.Count), Accuracy(top.Select(p => p.Accuracy).ToList()));
            }

            var onePerMap = plays.Where(p => p.Pp > 0 && (client == Client.Overall || p.Client == client))
                                 .GroupBy(p => p.BeatmapMd5)
                                 .Select(onMap => onMap.MaxBy(p => p.Pp)!);

            return Lazer(bestFirst(onePerMap, keys).Take(1000).Select(p => (p.Pp, p.Accuracy / 100)).ToList());
        }

        private static List<ManiaPlay> bestFirst(IEnumerable<ManiaPlay> plays, int keys) =>
            plays.Where(p => keysOf(p) == keys).OrderByDescending(p => p.Pp).ToList();

        private static int? keysOf(ManiaPlay play) => play.MapKeys is { } mapKeys
            ? ManiaKeys.OfPlay(mapKeys, play.Converted, ModFactory.Create(Rulesets.ById(3), play.Mods, play.ModsJson, null, false))
            : null;
    }
}
