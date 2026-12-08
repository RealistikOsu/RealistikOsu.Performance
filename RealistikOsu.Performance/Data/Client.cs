namespace RealistikOsu.Performance.Data
{
    /// <summary>
    /// Whose scores a player's totals are built from, numbered as <c>user_stats.client</c> stores it.
    /// </summary>
    public enum Client
    {
        Stable = 0,
        Lazer = 1,

        /// <summary>
        /// Stable and lazer taken together. Only pp and accuracy are kept for it.
        /// </summary>
        Overall = 2,
    }
}
