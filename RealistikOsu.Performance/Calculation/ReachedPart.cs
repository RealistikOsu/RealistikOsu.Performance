using System;
using System.Linq;
using osu.Game.Beatmaps;
using osu.Game.Rulesets.Objects;
using osu.Game.Rulesets.Scoring;

namespace RealistikOsu.Performance.Calculation
{
    /// <summary>
    /// Finds how far into a map a play that ended early got, from how many objects it judged.
    /// </summary>
    internal static class ReachedPart
    {
        /// <returns>The start time of the last object the play judged, or <c>null</c> when it judged none.</returns>
        public static double? LastStartTime(IBeatmap playable, PlayInput input)
        {
            bool catching = input.RulesetId == 2;
            int judged = input.Statistics!.Where(s => isObjectResult(s.Key) || (catching && s.Key is HitResult.LargeTickHit or HitResult.LargeTickMiss))
                              .Sum(s => s.Value);

            if (judged == 0)
                return null;

            foreach (var hitObject in playable.HitObjects)
            {
                int judgements = count(hitObject, catching);

                if (input.StableScoring && input.RulesetId == 3)
                    judgements = Math.Min(judgements, 1);

                judged -= judgements;

                if (judged <= 0)
                    return hitObject.StartTime;
            }

            return playable.HitObjects.LastOrDefault()?.StartTime;
        }

        private static int count(HitObject hitObject, bool catching)
        {
            var result = hitObject.Judgement.MaxResult;
            int own = result is HitResult.Great or HitResult.Perfect || (catching && result == HitResult.LargeTickHit) ? 1 : 0;

            return own + hitObject.NestedHitObjects.Sum(nested => count(nested, catching));
        }

        private static bool isObjectResult(HitResult result) =>
            result is HitResult.Perfect or HitResult.Great or HitResult.Good or HitResult.Ok or HitResult.Meh or HitResult.Miss;
    }
}
