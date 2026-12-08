namespace RealistikOsu.Performance.Data
{
    /// <summary>
    /// A row of <c>scores</c>, <c>scores_relax</c> or <c>scores_ap</c> joined to its beatmap.
    /// </summary>
    public class StableScore
    {
        public const string SELECT = @"SELECT s.id AS Id, s.userid AS UserId, s.max_combo AS MaxCombo, s.mods AS Mods,
            CAST(s.mods_json AS CHAR) AS ModsJson,
            s.`300_count` AS Count300, s.`100_count` AS Count100, s.`50_count` AS Count50,
            s.katus_count AS CountKatu, s.gekis_count AS CountGeki, s.misses_count AS CountMiss,
            s.play_mode AS PlayMode, s.completed AS Completed, COALESCE(s.pp, 0) AS Pp, b.beatmap_id AS BeatmapId,
            s.beatmap_md5 AS BeatmapMd5, b.dodge_the_beat AS DodgeTheBeat,
            COALESCE(s.score, 0) AS TotalScore, s.standardised_score AS StandardisedScore";

        public long Id { get; set; }

        public int UserId { get; set; }

        public int MaxCombo { get; set; }

        public int Mods { get; set; }

        public string? ModsJson { get; set; }

        public int Count300 { get; set; }

        public int Count100 { get; set; }

        public int Count50 { get; set; }

        public int CountKatu { get; set; }

        public int CountGeki { get; set; }

        public int CountMiss { get; set; }

        public int PlayMode { get; set; }

        public int Completed { get; set; }

        /// <summary>
        /// 0 is a quit and 1 a fail. 2 and 3 are passes, the latter the player's best on the map.
        /// </summary>
        public bool Passed => Completed is 2 or 3;

        public double Pp { get; set; }

        public int BeatmapId { get; set; }

        public string BeatmapMd5 { get; set; } = string.Empty;

        /// <summary>
        /// A catch map played by avoiding every object. It ranks by how much was avoided and never awards pp, so the
        /// score servers keep its best plays, and the pp stays 0.
        /// </summary>
        public bool DodgeTheBeat { get; set; }

        /// <summary>
        /// The score as stable counted it.
        /// </summary>
        public long TotalScore { get; set; }

        /// <summary>
        /// The score in lazer's scoring, or <c>null</c> when it hasn't been converted.
        /// </summary>
        public long? StandardisedScore { get; set; }
    }
}
