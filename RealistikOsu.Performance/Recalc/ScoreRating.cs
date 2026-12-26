using RealistikOsu.Performance.Data;

namespace RealistikOsu.Performance.Recalc
{
    /// <summary>
    /// What a score should have by the current calculation.
    /// </summary>
    /// <param name="TotalScore">The score in lazer's scoring.</param>
    public readonly record struct ScoreRating(StoredScore Score, double Pp, bool RankedMods, long? TotalScore);
}
