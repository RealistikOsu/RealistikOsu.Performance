using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Dapper;
using osu.Server.QueueProcessor;

namespace RealistikOsu.Performance.Queue
{
    /// <summary>
    /// Queues recent passes that are still on 0pp again, e.g. because their map's .osu couldn't be downloaded when they were set.
    /// </summary>
    public class UnratedScores
    {
        private static readonly TimeSpan interval = TimeSpan.FromMinutes(15);

        private readonly ScoreQueueProcessor queue;

        public UnratedScores(ScoreQueueProcessor queue)
        {
            this.queue = queue;
        }

        public async Task RunAsync(CancellationToken cancellationToken)
        {
            using var timer = new PeriodicTimer(interval);

            try
            {
                while (await timer.WaitForNextTickAsync(cancellationToken).ConfigureAwait(false))
                {
                    try
                    {
                        await queueAgainAsync().ConfigureAwait(false);
                    }
                    catch (Exception e)
                    {
                        Console.WriteLine($"Couldn't look for unrated scores: {e.Message}");
                    }
                }
            }
            catch (OperationCanceledException)
            {
            }
        }

        private async Task queueAgainAsync()
        {
            // What is still waiting for its first turn isn't stuck.
            if (queue.GetQueueSize() > 0)
                return;

            var items = await findAsync().ConfigureAwait(false);

            foreach (var item in items)
                queue.PushToQueue(item);

            if (items.Count > 0)
                Console.WriteLine($"Queued {items.Count} unrated scores again: {string.Join(", ", items)}");
        }

        private static async Task<List<ScoreItem>> findAsync()
        {
            using var connection = await DatabaseAccess.GetConnectionAsync().ConfigureAwait(false);

            var ids = await connection.QueryAsync<long>(
                @"SELECT s.id FROM scores_new s
                INNER JOIN beatmaps b ON b.beatmap_md5 = s.beatmap_md5
                WHERE s.variant IN (0, 1, 2) AND s.ended_at BETWEEN UTC_TIMESTAMP() - INTERVAL 1 DAY AND UTC_TIMESTAMP() - INTERVAL 5 MINUTE
                    AND s.status IN (2, 3) AND s.pp = 0 AND b.ranked IN (2, 3) AND b.dodge_the_beat = 0").ConfigureAwait(false);

            return ids.Select(id => new ScoreItem(id) { Recalc = true }).ToList();
        }
    }
}
