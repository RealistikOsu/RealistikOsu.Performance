using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Dapper;
using osu.Server.QueueProcessor;
using RealistikOsu.Performance.Data;

namespace RealistikOsu.Performance.Recalc
{
    /// <summary>
    /// The whole-server passes behind the recalculation commands. One bad score is logged and counted rather than
    /// stopping a pass that can take hours, and <see cref="ThrowIfFailed"/> reports them at the end.
    /// </summary>
    internal sealed class BulkRecalculation
    {
        private const int chunk_size = 100;
        private const int map_fetch_parallelism = 8;
        private const int user_parallelism = 16;

        // Seconds. These read whole tables, which takes longer than the driver's 30 s default while the server is busy.
        private const int bulk_query_timeout = 600;

        private readonly ScoreRecalculator recalculator;
        private int failures;

        public BulkRecalculation(ScoreRecalculator recalculator)
        {
            this.recalculator = recalculator;
        }

        public void ThrowIfFailed()
        {
            int failed = failures + recalculator.Unpublished;

            if (failed > 0)
                throw new InvalidOperationException($"{failed} recalculations failed, see the log above.");
        }

        /// <returns>The players whose scores were recalculated.</returns>
        public async Task<HashSet<int>> RecalculateModeScoresAsync(int mode, int rx, bool onlyZero)
        {
            var scores = await recalculateAsync(
                $@"s.client = 0 AND s.ruleset_id = @mode AND s.variant = @rx AND s.status IN (2, 3)
                {(onlyZero ? "AND s.pp = 0 AND b.ranked IN (2, 3)" : string.Empty)}", new { mode, rx }).ConfigureAwait(false);

            return scores.Select(s => s.UserId).ToHashSet();
        }

        /// <summary>
        /// Fills the converted score of the stable best plays that lack one.
        /// </summary>
        public async Task ConvertModeScoresAsync(int mode, int rx)
        {
            var scores = await loadAsync(
                "s.client = 0 AND s.ruleset_id = @mode AND s.variant = @rx AND s.status = 3 AND s.total_score IS NULL AND b.dodge_the_beat = 0",
                new { mode, rx }).ConfigureAwait(false);

            Console.WriteLine($"Converting {scores.Count} scores in mode {mode} (rx: {rx})");

            scores = await keepCachedAsync(scores).ConfigureAwait(false);

            await forEachScoreAsync<(long, long)>(scores,
                async s => (s.Id, await recalculator.ConvertScoreAsync(s).ConfigureAwait(false)),
                recalculator.StoreConvertedScoresAsync).ConfigureAwait(false);
        }

        /// <summary>
        /// Builds the overall totals of everyone with a play that counts towards them, or totals left from one.
        /// </summary>
        public async Task RecalculateModeOverallUsersAsync(int mode)
        {
            foreach (int variant in Variants.LazerVariants(mode))
            {
                var userIds = await playersOfAsync(Client.Overall, mode, variant).ConfigureAwait(false);
                await forEachAsync(userIds, user_parallelism, userId => recalculator.RecalculateOverallUserAsync(userId, mode, variant)).ConfigureAwait(false);
            }
        }

        public async Task RecalculateModeUsersAsync(int mode, int rx)
        {
            List<int> userIds;

            using (var connection = await DatabaseAccess.GetConnectionAsync().ConfigureAwait(false))
                userIds = (await connection.QueryAsync<int>("SELECT id FROM users", commandTimeout: bulk_query_timeout).ConfigureAwait(false)).ToList();

            await RecalculateUsersAsync(userIds, mode, rx).ConfigureAwait(false);
        }

        public Task RecalculateUsersAsync(IReadOnlyCollection<int> userIds, int mode, int rx) =>
            forEachAsync(userIds, user_parallelism, userId => recalculator.RecalculateUserAsync(userId, mode, rx));

        /// <returns>The players and variants whose scores were recalculated.</returns>
        public async Task<HashSet<(int UserId, int Variant)>> RecalculateModeLazerScoresAsync(int mode, bool onlyZero)
        {
            var scores = await recalculateAsync(
                $"s.client = 1 AND s.ruleset_id = @mode AND s.status IN (2, 3) AND b.ranked IN (2, 3) {(onlyZero ? "AND s.pp = 0" : string.Empty)}",
                new { mode }).ConfigureAwait(false);

            return scores.Select(s => (s.UserId, s.Variant)).ToHashSet();
        }

        public async Task RecalculateModeLazerUsersAsync(int mode)
        {
            foreach (int variant in Variants.LazerVariants(mode))
            {
                var userIds = await playersOfAsync(Client.Lazer, mode, variant).ConfigureAwait(false);
                await forEachAsync(userIds, user_parallelism, userId => recalculator.RecalculateLazerUserAsync(userId, mode, variant)).ConfigureAwait(false);
            }
        }

        public Task RecalculateLazerUsersAsync(IReadOnlyCollection<(int UserId, int Variant)> players, int mode) =>
            forEachAsync(players, user_parallelism, player => recalculator.RecalculateLazerUserAsync(player.UserId, mode, player.Variant));

        /// <summary>
        /// Everyone with a play that counts towards the client's totals, or with totals left from one.
        /// </summary>
        private static async Task<List<int>> playersOfAsync(Client client, int mode, int variant)
        {
            using var connection = await DatabaseAccess.GetConnectionAsync().ConfigureAwait(false);

            return (await connection.QueryAsync<int>(
                $@"SELECT u.id FROM users u INNER JOIN (
                    SELECT user_id AS id FROM scores_new
                    WHERE ruleset_id = @mode AND variant = @variant AND status IN (2, 3) AND ranked_mods = 1 AND pp > 0
                        {(client == Client.Lazer ? "AND client = 1" : string.Empty)}
                    UNION
                    SELECT user_id FROM user_stats WHERE client = @client AND variant = @variant AND mode = @mode AND pp > 0
                ) players USING(id)",
                new { mode, variant, client }, commandTimeout: bulk_query_timeout).ConfigureAwait(false)).ToList();
        }

        private static async Task<List<StoredScore>> loadAsync(string where, object param)
        {
            using var connection = await DatabaseAccess.GetConnectionAsync().ConfigureAwait(false);

            return (await connection.QueryAsync<StoredScore>($"{StoredScore.SELECT} WHERE {where}", param, commandTimeout: bulk_query_timeout)
                                    .ConfigureAwait(false)).ToList();
        }

        private async Task<List<StoredScore>> recalculateAsync(string where, object param)
        {
            var scores = await loadAsync(where, param).ConfigureAwait(false);
            scores = await keepCachedAsync(scores).ConfigureAwait(false);

            await forEachScoreAsync(scores, recalculator.RateScoreAsync, recalculator.StoreScoresAsync).ConfigureAwait(false);

            return scores;
        }

        /// <summary>
        /// Fetches each map the scores are on once, then drops the scores of a map that can't be had.
        /// </summary>
        private async Task<List<StoredScore>> keepCachedAsync(List<StoredScore> scores)
        {
            var ids = scores.Select(s => s.BeatmapId).Distinct().ToList();
            var missing = new ConcurrentBag<int>();

            await Parallel.ForEachAsync(ids, new ParallelOptions { MaxDegreeOfParallelism = map_fetch_parallelism }, async (id, _) =>
            {
                try
                {
                    await recalculator.Beatmaps.EnsureOnDiskAsync(id).ConfigureAwait(false);
                }
                catch (Exception e)
                {
                    Console.WriteLine($"Couldn't get .osu for beatmap {id}, skipping its scores: {e.Message}");
                    missing.Add(id);
                }
            }).ConfigureAwait(false);

            var skipped = missing.ToHashSet();

            return scores.Where(s => !skipped.Contains(s.BeatmapId)).OrderBy(s => s.BeatmapId).ToList();
        }

        /// <summary>
        /// Rates a chunk of scores at a time and stores what changed together, so it costs one disk flush rather than one each.
        /// </summary>
        private async Task forEachScoreAsync<TChange>(IReadOnlyCollection<StoredScore> scores, Func<StoredScore, Task<TChange?>> rate,
                                                      Func<IReadOnlyCollection<TChange>, Task> store)
            where TChange : struct
        {
            foreach (var chunk in scores.Chunk(chunk_size))
            {
                var changes = new ConcurrentQueue<TChange>();

                await forEachAsync(chunk, Environment.ProcessorCount * 2, async score =>
                {
                    if (await rate(score).ConfigureAwait(false) is { } change)
                        changes.Enqueue(change);
                }).ConfigureAwait(false);

                if (changes.IsEmpty)
                    continue;

                try
                {
                    await store(changes).ConfigureAwait(false);
                }
                catch (Exception e)
                {
                    Interlocked.Add(ref failures, changes.Count);
                    Console.WriteLine($"Couldn't store {changes.Count} recalculated scores: {e}");
                }
            }
        }

        private async Task forEachAsync<T>(IReadOnlyCollection<T> items, int parallelism, Func<T, Task> action)
        {
            foreach (var chunk in items.Chunk(chunk_size))
            {
                await Parallel.ForEachAsync(chunk, new ParallelOptions { MaxDegreeOfParallelism = parallelism }, async (item, _) =>
                {
                    try
                    {
                        await action(item).ConfigureAwait(false);
                    }
                    catch (Exception e)
                    {
                        Interlocked.Increment(ref failures);
                        Console.WriteLine($"Recalculation failed for {item}: {e}");
                    }
                }).ConfigureAwait(false);
            }
        }
    }
}
