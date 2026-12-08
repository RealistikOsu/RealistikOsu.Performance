using Newtonsoft.Json;
using osu.Server.QueueProcessor;
using RealistikOsu.Performance.Data;

namespace RealistikOsu.Performance.Queue
{
    /// <summary>
    /// A score whose pp is to be calculated, pushed to Redis as JSON, e.g. <c>{"table":"scores_relax","score_id":123}</c>.
    /// With the table <c>combined</c> it names a player instead, e.g. <c>{"table":"combined","user_id":1000}</c>, whose
    /// combined totals are to be rebuilt after scores were removed or the player returned to the boards.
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

        [JsonIgnore]
        public bool IsCombined => Table == "combined";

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

        public override string ToString() => IsCombined ? $"{Table}/{UserId}" : $"{Table}/{ScoreId}";
    }
}
