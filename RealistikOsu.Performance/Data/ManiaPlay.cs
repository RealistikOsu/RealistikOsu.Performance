namespace RealistikOsu.Performance.Data
{
    /// <summary>
    /// A stable best play or a lazer pass that counts towards a player's mania totals.
    /// </summary>
    public class ManiaPlay
    {
        public Client Client { get; set; }

        public int BeatmapId { get; set; }

        public string BeatmapMd5 { get; set; } = string.Empty;

        public bool Converted { get; set; }

        /// <summary>
        /// The map's keys without mods, or <c>null</c> when they haven't been looked up yet.
        /// </summary>
        public int? MapKeys { get; set; }

        /// <summary>
        /// Stable's mod bits. Lazer plays only have <see cref="ModsJson"/>.
        /// </summary>
        public int Mods { get; set; }

        public string? ModsJson { get; set; }

        public double Pp { get; set; }

        /// <summary>
        /// In percent.
        /// </summary>
        public double Accuracy { get; set; }
    }
}
