using System.Threading.Tasks;
using osu.Server.QueueProcessor;
using RealistikOsu.Performance.Data;
using RealistikOsu.Performance.Recalc;

namespace RealistikOsu.Performance.Queue
{
    /// <summary>
    /// Calculates the pp of each score pushed to the queue, then updates its player's totals and leaderboards.
    /// </summary>
    public class ScoreQueueProcessor : QueueProcessor<ScoreItem>
    {
        private readonly ScoreRecalculator recalculator;

        public ScoreQueueProcessor(ScoreRecalculator recalculator)
            : base(new QueueConfiguration
            {
                InputQueueName = Settings.QueueName,
                UseBlockingPop = true,
            })
        {
            this.recalculator = recalculator;
        }

        // The workers are blocked on this call, so the work runs on the default scheduler where its continuations can still run.
        protected override void ProcessResult(ScoreItem item) => Task.Run(() => processAsync(item)).GetAwaiter().GetResult();

        private async Task processAsync(ScoreItem item)
        {
            item.Tags = new[] { $"table:{item.Table}" };

            if (item.IsOverall)
            {
                await recalculator.RecalculateOverallUserAsync(item.UserId).ConfigureAwait(false);
                return;
            }

            var owner = await recalculator.RecalculateScoreAsync(item.ScoreId, restrictOverCap: !item.Recalc).ConfigureAwait(false);

            if (owner == null)
                return;

            if (owner.Client == Client.Lazer)
                await recalculator.RecalculateLazerUserAsync(owner.UserId, owner.Mode, owner.Variant, owner.BeatmapMd5).ConfigureAwait(false);
            else
                await recalculator.RecalculateUserAsync(owner.UserId, owner.Mode, owner.Variant, owner.BeatmapMd5).ConfigureAwait(false);
        }
    }
}
