using Newtonsoft.Json;
using osu.Server.QueueProcessor;
using RealistikOsu.Performance.Data;

namespace RealistikOsu.Performance.Queue
{
    /// <summary>
    /// A score whose pp is to be calculated, pushed to Redis as JSON, e.g. <c>{"table":"scores_relax","score_id":123}</c>.
    /// With the table <c>overall</c> it names a player instead, e.g. <c>{"table":"overall","user_id":1000}</c>, whose
    /// overall totals are to be rebuilt after scores were removed or the player returned to the boards.
    /// </summary>
    public class ScoreItem : QueueItem
    {
        /// <summary>
        /// Where the score is stored. One of <c>scores</c>, <c>scores_relax</c>, <c>scores_ap</c> and <c>lazer_scores</c>.
        /// </summary>
        [JsonProperty("table")]
        public string Table { get; set; } = string.Empty;

        [JsonProperty("score_id")]
        public long ScoreId { get; set; }

        [JsonProperty("user_id")]
        public int UserId { get; set; }

        /// <summary>
        /// Set when the score isn't a new submission. Only a new one restricts its player for going over the pp cap.
        /// </summary>
        [JsonProperty("recalc")]
        public bool Recalc { get; set; }

        [JsonIgnore]
        public bool IsOverall => Table == "overall";

        [JsonIgnore]
        public bool IsLazer => Table == Variants.LAZER_SCORES_TABLE;

        public ScoreItem()
        {
        }

        public ScoreItem(string table, long scoreId)
        {
            Table = table;
            ScoreId = scoreId;
        }

        public override string ToString() => IsOverall ? $"{Table}/{UserId}" : $"{Table}/{ScoreId}";
    }
}
