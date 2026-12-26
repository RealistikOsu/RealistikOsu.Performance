using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using osu.Game.Rulesets.Scoring;

namespace RealistikOsu.Performance.Data
{
    /// <summary>
    /// A row of <c>scores_new</c> joined to its beatmap.
    /// </summary>
    public class StoredScore
    {
        // A stable play's list has Classic in it when the client sent it. Without one it was made from the bits, which
        // say as much.
        public const string SELECT = @"SELECT s.id AS Id, s.client AS Client, s.user_id AS UserId, s.ruleset_id AS RulesetId, s.variant AS Variant,
            s.status AS Status, s.ranked_mods AS RankedMods, s.max_combo AS MaxCombo, CAST(COALESCE(s.legacy_mods, 0) AS SIGNED) AS LegacyMods,
            IF(s.client = 1 OR JSON_CONTAINS(s.mods->'$[*].acronym', '""CL""'), CAST(s.mods AS CHAR), NULL) AS Mods,
            CAST(s.statistics AS CHAR) AS Statistics, s.pp AS Pp, s.total_score AS TotalScore, COALESCE(s.legacy_total_score, 0) AS LegacyTotalScore,
            b.beatmap_id AS BeatmapId, s.beatmap_md5 AS BeatmapMd5, b.ranked IN (2, 3) AS OnRankedMap, b.dodge_the_beat AS DodgeTheBeat
            FROM scores_new s
            INNER JOIN beatmaps b ON b.beatmap_md5 = s.beatmap_md5";

        public long Id { get; set; }

        public Client Client { get; set; }

        public int UserId { get; set; }

        public int RulesetId { get; set; }

        public int Variant { get; set; }

        /// <summary>
        /// 0 is a quit and 1 a fail. 2 and 3 are passes, the latter the player's best on the map with this client.
        /// </summary>
        public int Status { get; set; }

        public bool Passed => Status >= 2;

        public bool RankedMods { get; set; }

        public int MaxCombo { get; set; }

        /// <summary>
        /// Stable's mod bits, 0 for lazer.
        /// </summary>
        public int LegacyMods { get; set; }

        /// <summary>
        /// The mod list the client sent, or <c>null</c> when a stable play only came with <see cref="LegacyMods"/>.
        /// </summary>
        public string? Mods { get; set; }

        public string Statistics { get; set; } = "{}";

        public double Pp { get; set; }

        /// <summary>
        /// The score in lazer's scoring, or <c>null</c> for a stable play that hasn't been converted.
        /// </summary>
        public long? TotalScore { get; set; }

        /// <summary>
        /// The score as stable counted it.
        /// </summary>
        public long LegacyTotalScore { get; set; }

        public int BeatmapId { get; set; }

        public string BeatmapMd5 { get; set; } = string.Empty;

        /// <summary>
        /// Whether the map is ranked or approved, which are the ones that give pp.
        /// </summary>
        public bool OnRankedMap { get; set; }

        /// <summary>
        /// A catch map played by avoiding every object. It ranks by how much was avoided and never awards pp, so the
        /// score servers keep its best plays, and the pp stays 0.
        /// </summary>
        public bool DodgeTheBeat { get; set; }

        /// <summary>
        /// The hit results, without the geki and katu stable counts in modes where they only mark a combo.
        /// </summary>
        public Dictionary<HitResult, int> HitResults()
        {
            var results = JObject.Parse(Statistics);
            results.Remove("geki");
            results.Remove("katu");
            return results.ToObject<Dictionary<HitResult, int>>()!;
        }

        /// <summary>
        /// Every mod's acronym, for naming the play.
        /// </summary>
        public string ModAcronyms() => string.Concat(JArray.Parse(Mods ?? "[]").Select(m => (string?)m["acronym"]));
    }
}
