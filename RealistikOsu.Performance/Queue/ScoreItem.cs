using Newtonsoft.Json;
using osu.Server.QueueProcessor;

namespace RealistikOsu.Performance.Queue
{
    /// <summary>
    /// A score whose pp is to be calculated, pushed to Redis as JSON, e.g. <c>{"score_id":123}</c>. With the table
    /// <c>overall</c> it names a player instead, e.g. <c>{"table":"overall","user_id":1000}</c>, whose overall totals are to
    /// be rebuilt after scores were removed or the player returned to the boards.
    /// </summary>
    public class ScoreItem : QueueItem
    {
        /// <summary>
        /// <c>overall</c> for a player. A score was named by its table too, which its id alone does now.
        /// </summary>
        [JsonProperty("table")]
        public string Table { get; set; } = "scores";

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

        public ScoreItem()
        {
        }

        public ScoreItem(long scoreId)
        {
            ScoreId = scoreId;
        }

        public override string ToString() => IsOverall ? $"{Table}/{UserId}" : ScoreId.ToString();
    }
}
