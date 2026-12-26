using RealistikOsu.Performance.Data;

namespace RealistikOsu.Performance.Recalc
{
    /// <summary>
    /// Whose totals a recalculated score belongs to. <see cref="BeatmapMd5"/> is the map it was played on, the only one
    /// whose best play it can change.
    /// </summary>
    public sealed record ScoreOwner(int UserId, Client Client, int Mode, int Variant, string BeatmapMd5);
}
