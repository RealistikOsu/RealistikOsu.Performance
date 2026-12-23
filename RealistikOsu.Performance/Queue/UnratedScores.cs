using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Dapper;
using osu.Server.QueueProcessor;
using RealistikOsu.Performance.Data;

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

            var items = new List<ScoreItem>();

            for (int rx = 0; rx < 3; rx++)
            {
                string table = Variants.ScoresTable(rx);

                // No index starts with the time, so the newest ids narrow it down. That is well over a day of plays.
                var ids = await connection.QueryAsync<long>(
                    $@"SELECT s.id FROM {table} s
                    INNER JOIN beatmaps b USING(beatmap_md5)
                    WHERE s.id > (SELECT MAX(id) FROM {table}) - 20000
                        AND s.time BETWEEN UNIX_TIMESTAMP() - 86400 AND UNIX_TIMESTAMP() - 300
                        AND s.completed IN (2, 3) AND s.pp = 0 AND b.ranked IN (2, 3) AND b.dodge_the_beat = 0").ConfigureAwait(false);

                items.AddRange(ids.Select(id => new ScoreItem(table, id) { Recalc = true }));
            }

            var lazerIds = await connection.QueryAsync<long>(
                $@"SELECT l.id FROM {Variants.LAZER_SCORES_TABLE} l
                INNER JOIN beatmaps b ON b.beatmap_md5 = l.beatmap_md5
                WHERE l.id > (SELECT MAX(id) FROM {Variants.LAZER_SCORES_TABLE}) - 20000
                    AND l.created_at BETWEEN NOW() - INTERVAL 1 DAY AND NOW() - INTERVAL 5 MINUTE
                    AND l.passed = 1 AND l.pp = 0 AND b.ranked IN (2, 3) AND b.dodge_the_beat = 0").ConfigureAwait(false);

            items.AddRange(lazerIds.Select(id => new ScoreItem(Variants.LAZER_SCORES_TABLE, id) { Recalc = true }));

            return items;
        }
    }
}
