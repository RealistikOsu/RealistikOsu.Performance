using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Dapper;
using MySqlConnector;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using osu.Game.Online.API;
using osu.Game.Rulesets.Scoring;
using osu.Server.QueueProcessor;
using RealistikOsu.Performance.Beatmaps;
using RealistikOsu.Performance.Calculation;
using RealistikOsu.Performance.Data;
using StackExchange.Redis;

namespace RealistikOsu.Performance.Recalc
{
    /// <summary>
    /// Recalculates the pp of stored scores and the totals and leaderboards of the players they belong to.
    /// </summary>
    public sealed class ScoreRecalculator
    {
        private const int status_batch_size = 1000;

        // The account score servers act as, as on stable.
        private const int bot_user_id = 999;

        private static readonly HttpClient webhook = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };

        private readonly PlayCalculator calculator;
        private readonly IConnectionMultiplexer redis;
        private int unpublished;

        public BeatmapFiles Beatmaps { get; }

        /// <summary>
        /// Scores whose new pp was stored but never reached the score servers.
        /// </summary>
        public int Unpublished => unpublished;

        public ScoreRecalculator(PlayCalculator calculator, BeatmapFiles beatmaps, IConnectionMultiplexer redis)
        {
            this.calculator = calculator;
            this.redis = redis;

            Beatmaps = beatmaps;
        }

        /// <summary>
        /// Recalculates a stable score's pp from the counts it stores.
        /// </summary>
        /// <returns>
        /// The score's owner, whose totals the pp counts towards, or <c>null</c> when the score is missing, failed or quit.
        /// </returns>
        public async Task<ScoreOwner?> RecalculateScoreAsync(string table, long scoreId)
        {
            int rx = Variants.RxOfScoresTable(table);

            using var connection = await DatabaseAccess.GetConnectionAsync().ConfigureAwait(false);

            var score = await connection.QuerySingleOrDefaultAsync<StableScore>(
                $"{StableScore.SELECT} FROM {table} s INNER JOIN beatmaps b USING(beatmap_md5) WHERE s.id = @scoreId",
                new { scoreId }).ConfigureAwait(false);

            if (score == null)
                return null;

            await RecalculateScoreAsync(table, score).ConfigureAwait(false);
            return score.Passed ? new ScoreOwner(score.UserId, score.PlayMode, rx, score.BeatmapMd5) : null;
        }

        public async Task RecalculateScoreAsync(string table, StableScore score)
        {
            if (await RateScoreAsync(score).ConfigureAwait(false) is { } change)
                await StoreScoresAsync(table, new[] { change }).ConfigureAwait(false);
        }

        /// <returns>The score with the pp and converted score it should have, or <c>null</c> when it has those already.</returns>
        public async Task<(StableScore Score, double Pp, long? StandardisedScore)?> RateScoreAsync(StableScore score)
        {
            double pp = 0;
            long? standardised = score.StandardisedScore;

            if (!score.DodgeTheBeat)
            {
                var ruleset = Rulesets.ById(score.PlayMode);

                // Stable scores are scored the classic way, which the Classic mod stands for.
                var result = await calculator.CalculateAsync(new PlayInput
                {
                    BeatmapId = score.BeatmapId,
                    BeatmapMd5 = score.BeatmapMd5,
                    RulesetId = score.PlayMode,
                    Mods = ModFactory.Create(ruleset, score.Mods, score.ModsJson, null, true),
                    MaxCombo = score.MaxCombo,
                    Statistics = StableStatistics.Of(score),
                    Unfinished = !score.Passed,
                    StableScoring = true,
                }).ConfigureAwait(false);

                pp = Math.Round(result.Pp, 2);

                // Only a pass can be the best play that is shown beside lazer's.
                if (score.Passed)
                    standardised = await tryConvertScoreAsync(score).ConfigureAwait(false) ?? standardised;
            }

            if (Math.Abs(pp - score.Pp) < 0.005 && standardised == score.StandardisedScore)
                return null;

            return (score, pp, standardised);
        }

        /// <returns>The stable score in lazer's scoring.</returns>
        public async Task<long> ConvertScoreAsync(StableScore score)
        {
            var ruleset = Rulesets.ById(score.PlayMode);
            var file = await Beatmaps.GetAsync(score.BeatmapId, score.BeatmapMd5).ConfigureAwait(false);
            var mods = ModFactory.Create(ruleset, score.Mods, score.ModsJson, null, true);

            return StandardisedScore.FromStable(file, ruleset, mods, StableStatistics.Of(score), score.MaxCombo, score.TotalScore);
        }

        public async Task StoreStandardisedScoresAsync(string table, IReadOnlyCollection<(long Id, long StandardisedScore)> changes)
        {
            using var connection = await DatabaseAccess.GetConnectionAsync().ConfigureAwait(false);
            using var transaction = changes.Count > 1 ? await connection.BeginTransactionAsync().ConfigureAwait(false) : null;

            await connection.ExecuteAsync($"UPDATE {table} SET standardised_score = @standardised WHERE id = @id",
                changes.Select(c => new { standardised = c.StandardisedScore, id = c.Id }), transaction).ConfigureAwait(false);

            if (transaction != null)
                await transaction.CommitAsync().ConfigureAwait(false);
        }

        // A score that can't be converted is only left off the overall map leaderboard, which mustn't cost it its pp
        // or hold up its player's totals.
        private async Task<long?> tryConvertScoreAsync(StableScore score)
        {
            try
            {
                return await ConvertScoreAsync(score).ConfigureAwait(false);
            }
            catch (Exception e)
            {
                Console.WriteLine($"Couldn't convert score ID {score.Id} (mode: {score.PlayMode}) to standardised scoring: {e}");
                return null;
            }
        }

        /// <summary>
        /// Writes rated stable scores in one commit, then tells the score servers about the best plays among them.
        /// </summary>
        public async Task StoreScoresAsync(string table, IReadOnlyCollection<(StableScore Score, double Pp, long? StandardisedScore)> changes)
        {
            int rx = Variants.RxOfScoresTable(table);

            using (var connection = await DatabaseAccess.GetConnectionAsync().ConfigureAwait(false))
            {
                using var transaction = changes.Count > 1 ? await connection.BeginTransactionAsync().ConfigureAwait(false) : null;

                await connection.ExecuteAsync($"UPDATE {table} SET pp = @pp, standardised_score = @standardised WHERE id = @id",
                    changes.Select(c => new { pp = c.Pp, standardised = c.StandardisedScore, id = c.Score.Id }), transaction).ConfigureAwait(false);

                if (transaction != null)
                    await transaction.CommitAsync().ConfigureAwait(false);
            }

            foreach (var (score, pp, _) in changes)
            {
                // Only a player's best play is cached.
                if (score.Completed == 3 && Math.Abs(pp - score.Pp) >= 0.005)
                {
                    // The pp is committed, so a rerun would see no change and the rest of the batch must go out now.
                    try
                    {
                        await publishAsync("cache:update_score_pp", new JObject
                        {
                            ["beatmap_id"] = score.BeatmapId,
                            ["user_id"] = score.UserId,
                            ["score_id"] = score.Id,
                            ["new_pp"] = pp,
                            ["mode_vn"] = score.PlayMode,
                            ["relax"] = rx,
                        }.ToString(Formatting.None)).ConfigureAwait(false);
                    }
                    catch (Exception e) when (e is RedisException or RedisTimeoutException)
                    {
                        Interlocked.Increment(ref unpublished);
                        Console.WriteLine($"Stored the pp of score ID {score.Id} but couldn't publish it: {e.Message}");
                    }
                }

                Console.WriteLine($"Recalculated score ID {score.Id} (mode: {score.PlayMode}) | {score.Pp} -> {pp}");
            }
        }

        /// <returns>
        /// The score's owner, whose totals the pp counts towards, or <c>null</c> when the score is missing, failed, quit or
        /// isn't on a ranked or approved map.
        /// </returns>
        public async Task<ScoreOwner?> RecalculateLazerScoreAsync(long scoreId, bool restrictOverCap)
        {
            using var connection = await DatabaseAccess.GetConnectionAsync().ConfigureAwait(false);

            var score = await connection.QuerySingleOrDefaultAsync<LazerScore>(
                $"{LazerScore.SELECT} WHERE l.id = @scoreId AND b.ranked IN (2, 3)",
                new { scoreId }).ConfigureAwait(false);

            if (score == null)
                return null;

            // A new pass over the cap restricts its player, like stable's submit gate. Recalculations never restrict.
            if (await rateLazerScoreAsync(score, restrictOverCap && score.Passed).ConfigureAwait(false) is { } change)
                await StoreLazerScoresAsync(new[] { change }).ConfigureAwait(false);

            return score.Passed ? new ScoreOwner(score.UserId, score.RulesetId, score.Variant) : null;
        }

        /// <returns>The score with what it should have, or <c>null</c> when it has that already.</returns>
        public Task<(LazerScore Score, double Pp, bool RankedMods)?> RateLazerScoreAsync(LazerScore score) =>
            rateLazerScoreAsync(score, restrictOverCap: false);

        private async Task<(LazerScore Score, double Pp, bool RankedMods)?> rateLazerScoreAsync(LazerScore score, bool restrictOverCap)
        {
            var ruleset = Rulesets.ById(score.RulesetId);

            var mods = ModFactory.FromApiMods(ruleset, JsonConvert.DeserializeObject<APIMod[]>(score.Mods) ?? Array.Empty<APIMod>());
            var statistics = JsonConvert.DeserializeObject<Dictionary<HitResult, int>>(score.Statistics) ?? new Dictionary<HitResult, int>();

            // A result the score doesn't list didn't happen, which the calculator must not read as all hit.
            foreach (var result in Enum.GetValues<HitResult>())
                statistics.TryAdd(result, 0);

            var calculation = await calculator.CalculateAsync(new PlayInput
            {
                BeatmapId = score.BeatmapId,
                BeatmapMd5 = score.BeatmapMd5,
                RulesetId = score.RulesetId,
                Mods = mods,
                MaxCombo = score.MaxCombo,
                Statistics = statistics,
                Unfinished = !score.Passed,
            }).ConfigureAwait(false);

            double pp = Math.Round(calculation.Pp, 2);
            bool rankedMods = LazerMods.IsRanked(score.RulesetId, score.Mods);

            // The cap restricts the player and never touches what the play is worth.
            if (restrictOverCap && pp > 0 && await exceedsPpCapAsync(score, pp, rankedMods).ConfigureAwait(false))
                await restrictOverCapAsync(score, pp).ConfigureAwait(false);

            if (Math.Abs(pp - score.Pp) < 0.005 && rankedMods == score.RankedMods)
                return null;

            return (score, pp, rankedMods);
        }

        public async Task StoreLazerScoresAsync(IReadOnlyCollection<(LazerScore Score, double Pp, bool RankedMods)> changes)
        {
            using var connection = await DatabaseAccess.GetConnectionAsync().ConfigureAwait(false);
            using var transaction = changes.Count > 1 ? await connection.BeginTransactionAsync().ConfigureAwait(false) : null;

            await connection.ExecuteAsync("UPDATE lazer_scores SET pp = @pp, ranked_mods = @rankedMods WHERE id = @id",
                changes.Select(c => new { pp = c.Pp, rankedMods = c.RankedMods, id = c.Score.Id }), transaction).ConfigureAwait(false);

            if (transaction != null)
                await transaction.CommitAsync().ConfigureAwait(false);

            foreach (var (score, pp, _) in changes)
                Console.WriteLine($"Recalculated lazer score ID {score.Id} (mode: {score.RulesetId}) | {score.Pp} -> {pp}");
        }

        /// <summary>
        /// Settles which of the player's scores on each map is their best, then rebuilds their pp, accuracy and leaderboard places.
        /// </summary>
        /// <param name="beatmapMd5">Settles only this map's best play, for when one score changed. Null settles every map.</param>
        public async Task RecalculateUserAsync(int userId, int mode, int rx, string? beatmapMd5 = null)
        {
            string table = Variants.ScoresTable(rx);

            using var connection = await DatabaseAccess.GetConnectionAsync().ConfigureAwait(false);

            var promoted = await recalculateStatusesAsync(connection, table, userId, mode, beatmapMd5).ConfigureAwait(false);

            if (promoted.Count > 0)
                await convertNewBestsAsync(connection, table, promoted).ConfigureAwait(false);

            var top = (await connection.QueryAsync<BestPlay>(
                $@"SELECT COALESCE(s.pp, 0) AS Pp, s.accuracy AS Accuracy FROM {table} s INNER JOIN beatmaps b USING(beatmap_md5)
                WHERE s.userid = @userId AND s.completed = 3 AND s.play_mode = @mode AND b.ranked IN (3, 2)
                AND b.dodge_the_beat = 0
                ORDER BY s.pp DESC LIMIT 100", new { userId, mode }).ConfigureAwait(false)).ToList();

            // Fewer than the limit means those were all of them.
            int scoreCount = top.Count < 100
                ? top.Count
                : await connection.ExecuteScalarAsync<int>(
                    $@"SELECT COUNT(s.id) FROM {table} s INNER JOIN beatmaps b USING(beatmap_md5)
                    WHERE s.userid = @userId AND s.completed = 3 AND s.play_mode = @mode AND b.ranked IN (3, 2)
                    AND b.dodge_the_beat = 0",
                    new { userId, mode }).ConfigureAwait(false);

            int newPp = PerformanceTotals.Weighted(top.Select(p => p.Pp).ToList(), scoreCount);
            float newAccuracy = PerformanceTotals.Accuracy(top.Select(p => p.Accuracy).ToList());

            await storeTotalsAsync(connection, userId, Client.Stable, rx, mode, newPp, newAccuracy).ConfigureAwait(false);

            await RecalculateOverallUserAsync(userId, mode, rx).ConfigureAwait(false);

            await publishAsync("peppy:update_cached_stats", userId.ToString()).ConfigureAwait(false);

            Console.WriteLine($"Recalculated user {userId} in mode {mode} (rx: {rx}) | pp: {newPp}");
        }

        /// <summary>
        /// Rebuilds a lazer player's pp and accuracy for a mode and variant from their best play on each ranked map.
        /// </summary>
        public async Task RecalculateLazerUserAsync(int userId, int mode, int variant)
        {
            using var connection = await DatabaseAccess.GetConnectionAsync().ConfigureAwait(false);

            var plays = (await connection.QueryAsync<BestPlay>(
                @"SELECT best.pp AS Pp, best.accuracy AS Accuracy FROM (
                    SELECT l.pp, l.accuracy, ROW_NUMBER() OVER (PARTITION BY l.beatmap_md5 ORDER BY l.pp DESC) AS rn
                    FROM lazer_scores l
                    INNER JOIN beatmaps b USING(beatmap_md5)
                    WHERE l.user_id = @userId AND l.ruleset_id = @mode AND l.variant = @variant AND l.ranked_mods = 1 AND l.passed = 1
                        AND l.pp > 0 AND b.ranked IN (2, 3)
                ) best
                WHERE best.rn = 1
                ORDER BY best.pp DESC
                LIMIT 1000", new { userId, mode, variant }).ConfigureAwait(false)).ToList();

            var (newPp, accuracy) = PerformanceTotals.Lazer(plays.Select(p => (p.Pp, p.Accuracy)).ToList());

            await storeTotalsAsync(connection, userId, Client.Lazer, variant, mode, newPp, accuracy).ConfigureAwait(false);

            await RecalculateOverallUserAsync(userId, mode, variant).ConfigureAwait(false);

            await publishAsync("peppy:update_cached_stats", userId.ToString()).ConfigureAwait(false);

            Console.WriteLine($"Recalculated lazer user {userId} in mode {mode} (variant: {variant}) | pp: {newPp}");
        }

        /// <summary>
        /// Rebuilds a player's overall totals in every mode and variant. Their stable best plays are settled first, as
        /// scores can be removed without another play on the map taking their place.
        /// </summary>
        public async Task RecalculateOverallUserAsync(int userId)
        {
            using var connection = await DatabaseAccess.GetConnectionAsync().ConfigureAwait(false);

            for (int mode = 0; mode < 4; mode++)
            {
                foreach (int variant in Variants.LazerVariants(mode))
                {
                    string table = Variants.ScoresTable(variant);
                    var promoted = await recalculateStatusesAsync(connection, table, userId, mode, null).ConfigureAwait(false);

                    if (promoted.Count > 0)
                        await convertNewBestsAsync(connection, table, promoted).ConfigureAwait(false);

                    await RecalculateOverallUserAsync(userId, mode, variant).ConfigureAwait(false);
                }
            }
        }

        /// <summary>
        /// Rebuilds a player's overall totals from their best play on each ranked map, whether stable or lazer set it.
        /// </summary>
        public async Task RecalculateOverallUserAsync(int userId, int mode, int variant)
        {
            // Stable asks for relax and autopilot in every mode, but not every mode has a board for them.
            if (!Variants.LazerVariants(mode).Contains(variant))
                return;

            using var connection = await DatabaseAccess.GetConnectionAsync().ConfigureAwait(false);

            // Each half joins beatmaps itself, as the two tables' checksums differ in character set and a join on the
            // union couldn't use the index.
            var plays = (await connection.QueryAsync<BestPlay>(
                $@"SELECT best.pp AS Pp, best.accuracy AS Accuracy FROM (
                    SELECT plays.pp, plays.accuracy, ROW_NUMBER() OVER (PARTITION BY plays.beatmap_md5 ORDER BY plays.pp DESC) AS rn
                    FROM (
                        SELECT s.beatmap_md5, s.pp, s.accuracy / 100 AS accuracy
                        FROM {Variants.ScoresTable(variant)} s
                        INNER JOIN beatmaps b USING(beatmap_md5)
                        WHERE s.userid = @userId AND s.play_mode = @mode AND s.completed = 3
                            AND s.pp > 0 AND b.ranked IN (2, 3) AND b.dodge_the_beat = 0
                        UNION ALL
                        SELECT l.beatmap_md5, l.pp, l.accuracy
                        FROM lazer_scores l
                        INNER JOIN beatmaps b USING(beatmap_md5)
                        WHERE l.user_id = @userId AND l.ruleset_id = @mode AND l.variant = @variant AND l.ranked_mods = 1 AND l.passed = 1
                            AND l.pp > 0 AND b.ranked IN (2, 3) AND b.dodge_the_beat = 0
                    ) plays
                ) best
                WHERE best.rn = 1
                ORDER BY best.pp DESC
                LIMIT 1000", new { userId, mode, variant }).ConfigureAwait(false)).ToList();

            var (newPp, accuracy) = PerformanceTotals.Lazer(plays.Select(p => (p.Pp, p.Accuracy)).ToList());

            await storeTotalsAsync(connection, userId, Client.Overall, variant, mode, newPp, accuracy).ConfigureAwait(false);

            if (mode == 3)
                await recalculateManiaKeysAsync(connection, userId).ConfigureAwait(false);

            Console.WriteLine($"Recalculated overall user {userId} in mode {mode} (variant: {variant}) | pp: {newPp}");
        }

        /// <summary>
        /// Writes a player's pp and accuracy and puts the pp on the global and country leaderboards.
        /// </summary>
        private async Task storeTotalsAsync(MySqlConnection connection, int userId, Client client, int variant, int mode, int pp, float accuracy)
        {
            // Stable asks for relax and autopilot in modes that have no row for them, which leaves this nothing to update.
            await connection.ExecuteAsync(
                @"UPDATE user_stats SET pp = @pp, accuracy = @accuracy
                WHERE user_id = @userId AND client = @client AND variant = @variant AND mode = @mode",
                new { pp, accuracy, userId, client, variant, mode }).ConfigureAwait(false);

            string board = $"{Variants.LeaderboardKey(client, variant)}:{Variants.ModeKey(mode)}";

            // The stable boards keep a player who is down to no pp, the others drop them.
            await placeOnBoardAsync(connection, userId, board, pp, pp > 0 || client == Client.Stable).ConfigureAwait(false);
        }

        private async Task placeOnBoardAsync(MySqlConnection connection, int userId, string board, int pp, bool keep)
        {
            var user = await connection.QuerySingleAsync<BoardPlayer>(
                "SELECT country AS Country, privileges AS Privileges, latest_activity AS LatestActivity FROM users WHERE id = @userId",
                new { userId }).ConfigureAwait(false);

            if (user.IsRestricted || user.IsInactive(DateTimeOffset.UtcNow))
                return;

            var db = redis.GetDatabase();
            string countryBoard = $"{board}:{user.Country.ToLowerInvariant()}";

            if (keep)
            {
                await db.SortedSetAddAsync(board, userId.ToString(), pp).ConfigureAwait(false);
                await db.SortedSetAddAsync(countryBoard, userId.ToString(), pp).ConfigureAwait(false);
            }
            else
            {
                await db.SortedSetRemoveAsync(board, userId.ToString()).ConfigureAwait(false);
                await db.SortedSetRemoveAsync(countryBoard, userId.ToString()).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// Rebuilds a player's 4K and 7K totals on every client. Like the mode's own totals they take one play per map, so a
        /// converted map counts for the keys it was played best with.
        /// </summary>
        private async Task recalculateManiaKeysAsync(MySqlConnection connection, int userId)
        {
            var plays = (await connection.QueryAsync<ManiaPlay>(
                @"SELECT 0 AS Client, b.beatmap_id AS BeatmapId, b.beatmap_md5 AS BeatmapMd5, b.mode <> 3 AS Converted, k.key_count AS MapKeys,
                    s.mods AS Mods, CAST(s.mods_json AS CHAR) AS ModsJson, COALESCE(s.pp, 0) AS Pp, s.accuracy AS Accuracy
                FROM scores s
                INNER JOIN beatmaps b USING(beatmap_md5)
                LEFT JOIN mania_keys k ON k.beatmap_md5 = b.beatmap_md5
                WHERE s.userid = @userId AND s.play_mode = 3 AND s.completed = 3 AND b.ranked IN (2, 3)
                UNION ALL
                SELECT 1, b.beatmap_id, b.beatmap_md5, b.mode <> 3, k.key_count, 0, CAST(l.mods AS CHAR), l.pp, l.accuracy * 100
                FROM lazer_scores l
                INNER JOIN beatmaps b USING(beatmap_md5)
                LEFT JOIN mania_keys k ON k.beatmap_md5 = b.beatmap_md5
                WHERE l.user_id = @userId AND l.ruleset_id = 3 AND l.variant = 0 AND l.ranked_mods = 1 AND l.passed = 1
                    AND l.pp > 0 AND b.ranked IN (2, 3)",
                new { userId }).ConfigureAwait(false)).ToList();

            foreach (var onMap in plays.Where(p => p.MapKeys == null).GroupBy(p => p.BeatmapMd5))
            {
                int? keys = await lookUpKeysAsync(connection, onMap.First()).ConfigureAwait(false);

                foreach (var play in onMap)
                    play.MapKeys = keys;
            }

            foreach (var client in Enum.GetValues<Client>())
            {
                foreach (int keys in ManiaKeys.Ranked)
                {
                    var (pp, accuracy) = PerformanceTotals.OfKeys(plays, client, keys);

                    if (pp > 0)
                    {
                        await connection.ExecuteAsync(
                            @"INSERT INTO user_mania_key_stats (user_id, client, key_count, pp, accuracy) VALUES (@userId, @client, @keys, @pp, @accuracy) AS new
                            ON DUPLICATE KEY UPDATE pp = new.pp, accuracy = new.accuracy",
                            new { userId, client, keys, pp, accuracy }).ConfigureAwait(false);
                    }
                    else
                    {
                        await connection.ExecuteAsync(
                            "DELETE FROM user_mania_key_stats WHERE user_id = @userId AND client = @client AND key_count = @keys",
                            new { userId, client, keys }).ConfigureAwait(false);
                    }

                    await placeOnBoardAsync(connection, userId, Variants.ManiaKeysLeaderboard(client, keys), pp, pp > 0).ConfigureAwait(false);
                }
            }
        }

        // A map whose file can't be had only leaves its plays out of the 4K and 7K totals.
        private async Task<int?> lookUpKeysAsync(MySqlConnection connection, ManiaPlay play)
        {
            try
            {
                int keys = ManiaKeys.OfMap(await Beatmaps.GetAsync(play.BeatmapId).ConfigureAwait(false));

                await connection.ExecuteAsync("INSERT IGNORE INTO mania_keys (beatmap_md5, key_count) VALUES (@md5, @keys)",
                    new { md5 = play.BeatmapMd5, keys }).ConfigureAwait(false);

                return keys;
            }
            catch (Exception e)
            {
                Console.WriteLine($"Couldn't get the keys of beatmap {play.BeatmapId}: {e.Message}");
                return null;
            }
        }

        /// <summary>
        /// Whether a lazer play is worth more than the cap of its mode and variant, unless its player is whitelisted for it,
        /// carries the verified badge or has a better play with the same mods.
        /// </summary>
        private static async Task<bool> exceedsPpCapAsync(LazerScore score, double pp, bool rankedMods)
        {
            using var connection = await DatabaseAccess.GetConnectionAsync().ConfigureAwait(false);

            var limit = await connection.QuerySingleOrDefaultAsync<PpLimit>(
                @"SELECT CAST(pp AS DOUBLE) AS Pp, CAST(flashlight_pp AS DOUBLE) AS FlashlightPp FROM pp_limits
                WHERE mode = @mode AND relax = @variant LIMIT 1",
                new { mode = score.RulesetId, variant = score.Variant }).ConfigureAwait(false);

            bool flashlight = JArray.Parse(score.Mods).Any(m => (string?)m["acronym"] == "FL");

            if (limit == null || !limit.IsExceededBy(pp, flashlight, rankedMods))
                return false;

            int whitelisted = await connection.ExecuteScalarAsync<int>(
                "SELECT COUNT(*) FROM whitelist WHERE user_id = @userId AND (modes & (1 << @bit)) <> 0",
                new { userId = score.UserId, bit = PpLimit.WhitelistBit(score.RulesetId, score.Variant) }).ConfigureAwait(false);

            if (whitelisted > 0)
                return false;

            if (Settings.VerifiedBadgeId > 0)
            {
                int verified = await connection.ExecuteScalarAsync<int>(
                    "SELECT COUNT(*) FROM user_badges WHERE `user` = @userId AND badge = @badge",
                    new { userId = score.UserId, badge = Settings.VerifiedBadgeId }).ConfigureAwait(false);

                if (verified > 0)
                    return false;
            }

            return !await hasPlayWorthAsync(connection, score, pp).ConfigureAwait(false);
        }

        /// <summary>
        /// Whether the player already has a play of either client worth at least this much, with the same mods.
        /// </summary>
        private static async Task<bool> hasPlayWorthAsync(MySqlConnection connection, LazerScore score, double pp)
        {
            var param = new { userId = score.UserId, mode = score.RulesetId, variant = score.Variant, id = score.Id, pp };

            var stable = await connection.QueryAsync<int>(
                $@"SELECT s.mods FROM {Variants.ScoresTable(score.Variant)} s
                INNER JOIN beatmaps b ON b.beatmap_md5 = s.beatmap_md5
                WHERE s.userid = @userId AND s.play_mode = @mode AND s.completed IN (2, 3) AND s.pp >= @pp
                AND b.ranked IN (2, 3)", param).ConfigureAwait(false);
            var lazer = await connection.QueryAsync<string>(
                @"SELECT CAST(l.mods AS CHAR) FROM lazer_scores l
                INNER JOIN beatmaps b ON b.beatmap_md5 = l.beatmap_md5
                WHERE l.user_id = @userId AND l.ruleset_id = @mode AND l.variant = @variant AND l.passed = 1
                AND l.ranked_mods = 1 AND l.pp >= @pp AND l.id <> @id AND b.ranked IN (2, 3)", param).ConfigureAwait(false);

            return stable.Select(ModCombo.OfBits).Concat(lazer.Select(ModCombo.OfList)).Contains(ModCombo.OfList(score.Mods));
        }

        /// <returns>The scores that became their map's best play.</returns>
        private static async Task<List<long>> recalculateStatusesAsync(MySqlConnection connection, string table, int userId, int mode, string? beatmapMd5)
        {
            // A dodge the beat map has its own rule for the best play, which the score servers apply.
            var scores = await connection.QueryAsync<StatusRow>(
                $@"SELECT s.id AS Id, s.beatmap_md5 AS BeatmapMd5, s.completed AS Completed FROM {table} s
                WHERE s.userid = @userId AND s.play_mode = @mode AND s.completed IN (2, 3)
                AND (@beatmapMd5 IS NULL OR s.beatmap_md5 = @beatmapMd5)
                AND NOT EXISTS (SELECT 1 FROM beatmaps b WHERE b.beatmap_md5 = s.beatmap_md5 AND b.dodge_the_beat = 1)
                ORDER BY s.beatmap_md5, s.pp DESC, s.id", new { userId, mode, beatmapMd5 }).ConfigureAwait(false);

            var bests = new List<long>();
            var others = new List<long>();

            foreach (var onMap in scores.GroupBy(s => s.BeatmapMd5))
            {
                foreach (var (score, index) in onMap.Select((s, i) => (s, i)))
                {
                    int status = index == 0 ? 3 : 2;

                    if (score.Completed != status)
                        (status == 3 ? bests : others).Add(score.Id);
                }
            }

            if (bests.Count == 0 && others.Count == 0)
                return bests;

            using var transaction = await connection.BeginTransactionAsync().ConfigureAwait(false);

            foreach (var ids in bests.Chunk(status_batch_size))
                await connection.ExecuteAsync($"UPDATE {table} SET completed = 3 WHERE id IN @ids", new { ids }, transaction).ConfigureAwait(false);

            foreach (var ids in others.Chunk(status_batch_size))
                await connection.ExecuteAsync($"UPDATE {table} SET completed = 2 WHERE id IN @ids", new { ids }, transaction).ConfigureAwait(false);

            await transaction.CommitAsync().ConfigureAwait(false);

            return bests;
        }

        private async Task convertNewBestsAsync(MySqlConnection connection, string table, IReadOnlyCollection<long> ids)
        {
            var unconverted = await connection.QueryAsync<StableScore>(
                $"{StableScore.SELECT} FROM {table} s INNER JOIN beatmaps b USING(beatmap_md5) WHERE s.id IN @ids AND s.standardised_score IS NULL",
                new { ids }).ConfigureAwait(false);

            foreach (var score in unconverted)
            {
                if (await tryConvertScoreAsync(score).ConfigureAwait(false) is { } standardised)
                    await StoreStandardisedScoresAsync(table, new[] { (score.Id, standardised) }).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// Restricts the player as stable's score server does for a play over the pp cap, and takes them off every leaderboard.
        /// </summary>
        private async Task restrictOverCapAsync(LazerScore score, double pp)
        {
            const string summary = "Surpassing PP cap as unverified!";

            using var connection = await DatabaseAccess.GetConnectionAsync().ConfigureAwait(false);

            var user = await connection.QuerySingleAsync<RestrictedUser>(
                "SELECT username AS Username, country AS Country, privileges AS Privileges FROM users WHERE id = @userId",
                new { userId = score.UserId }).ConfigureAwait(false);

            if ((user.Privileges & 1) == 0)
                return;

            string song = await connection.ExecuteScalarAsync<string?>(
                "SELECT song_name FROM beatmaps WHERE beatmap_md5 = @md5 LIMIT 1", new { md5 = score.BeatmapMd5 }).ConfigureAwait(false) ?? score.BeatmapMd5;
            string mods = string.Concat(JArray.Parse(score.Mods).Select(m => (string?)m["acronym"]));
            string detail = $"Performance queue: The user submitted a lazer score with PP higher than the PP cap. {song} +{mods} ({pp:F2}pp) ID: {score.Id}";

            await connection.ExecuteAsync(
                "UPDATE users SET privileges = privileges & ~1, ban_datetime = UNIX_TIMESTAMP(), ban_reason = @summary WHERE id = @userId",
                new { summary, userId = score.UserId }).ConfigureAwait(false);
            await connection.ExecuteAsync(
                @"INSERT INTO staff_logs (user_id, action, target_id, extra)
                  VALUES (@botId, 'user.restrict', @userId, JSON_OBJECT('name', @name, 'reason', @summary, 'detail', @detail))",
                new { botId = bot_user_id, userId = score.UserId, name = user.Username, summary, detail }).ConfigureAwait(false);

            await publishAsync("peppy:refresh_privs", score.UserId.ToString()).ConfigureAwait(false);

            var db = redis.GetDatabase();
            foreach (string board in Variants.AllLeaderboards(user.Country))
                await db.SortedSetRemoveAsync(board, score.UserId.ToString()).ConfigureAwait(false);

            await announceRestrictionAsync(user.Username, score.UserId, summary).ConfigureAwait(false);

            Console.WriteLine($"Restricted user {score.UserId} for lazer score ID {score.Id} at {pp}pp, over the cap");
        }

        // The restriction stands whether or not staff hear about it, so a webhook that fails is only logged.
        private static async Task announceRestrictionAsync(string username, int userId, string summary)
        {
            if (string.IsNullOrEmpty(Settings.AdminWebhookUrl))
                return;

            var embed = new JObject
            {
                ["title"] = "User Edited!",
                ["color"] = 4360181,
                ["description"] = $"{username} ({userId}) has just been restricted for {summary}!",
                ["author"] = new JObject
                {
                    ["name"] = "Performance Queue",
                    ["icon_url"] = "https://cdn3.iconfinder.com/data/icons/bold-blue-glyphs-free-samples/32/Info_Circle_Symbol_Information_Letter-512.png",
                },
                ["footer"] = new JObject { ["text"] = "This is an automated action performed by the server." },
            };
            var body = new JObject { ["embeds"] = new JArray(embed) };

            try
            {
                using var response = await webhook.PostAsync(Settings.AdminWebhookUrl,
                    new StringContent(body.ToString(Formatting.None), Encoding.UTF8, "application/json")).ConfigureAwait(false);
                response.EnsureSuccessStatusCode();
            }
            catch (Exception e) when (e is HttpRequestException or TaskCanceledException)
            {
                Console.WriteLine($"Restricted user {userId} but couldn't post to the admin webhook: {e.Message}");
            }
        }

        private Task publishAsync(string channel, string message) =>
            redis.GetSubscriber().PublishAsync(RedisChannel.Literal(channel), message);

        private sealed class RestrictedUser
        {
            public string Username { get; set; } = string.Empty;

            public string Country { get; set; } = string.Empty;

            public long Privileges { get; set; }
        }

        private sealed class StatusRow
        {
            public long Id { get; set; }

            public string BeatmapMd5 { get; set; } = string.Empty;

            public int Completed { get; set; }
        }

        private sealed class BestPlay
        {
            public double Pp { get; set; }

            public double Accuracy { get; set; }
        }
    }
}
