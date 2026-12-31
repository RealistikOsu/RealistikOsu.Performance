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
        /// Recalculates a score's pp from what it stores.
        /// </summary>
        /// <param name="restrictOverCap">Whether a lazer pass over the pp cap restricts its player, which only a new one does.
        /// Stable's submit gate checks its own.</param>
        /// <returns>
        /// The score's owner, whose totals the pp counts towards, or <c>null</c> when the score is missing, failed or quit, or
        /// a lazer one on a map that gives no pp.
        /// </returns>
        public async Task<ScoreOwner?> RecalculateScoreAsync(long scoreId, bool restrictOverCap = false)
        {
            using var connection = await DatabaseAccess.GetConnectionAsync().ConfigureAwait(false);

            var score = await connection.QuerySingleOrDefaultAsync<StoredScore>(
                $"{StoredScore.SELECT} WHERE s.id = @scoreId", new { scoreId }).ConfigureAwait(false);

            if (score == null || (score.Client == Client.Lazer && !score.OnRankedMap))
                return null;

            if (await rateScoreAsync(score, restrictOverCap && score.Passed).ConfigureAwait(false) is { } rating)
                await StoreScoresAsync(new[] { rating }).ConfigureAwait(false);

            return score.Passed ? new ScoreOwner(score.UserId, score.Client, score.RulesetId, score.Variant, score.BeatmapMd5) : null;
        }

        /// <returns>What the score should have, or <c>null</c> when it has that already.</returns>
        public Task<ScoreRating?> RateScoreAsync(StoredScore score) => rateScoreAsync(score, restrictOverCap: false);

        private async Task<ScoreRating?> rateScoreAsync(StoredScore score, bool restrictOverCap)
        {
            var rating = score.Client == Client.Lazer
                ? await rateLazerScoreAsync(score, restrictOverCap).ConfigureAwait(false)
                : await rateStableScoreAsync(score).ConfigureAwait(false);

            bool same = Math.Abs(rating.Pp - score.Pp) < 0.005 && rating.RankedMods == score.RankedMods && rating.TotalScore == score.TotalScore;
            return same ? null : rating;
        }

        private async Task<ScoreRating> rateStableScoreAsync(StoredScore score)
        {
            if (score.DodgeTheBeat)
                return new ScoreRating(score, 0, score.RankedMods, score.TotalScore);

            // Stable scores are scored the classic way, which the Classic mod stands for.
            var result = await calculator.CalculateAsync(new PlayInput
            {
                BeatmapId = score.BeatmapId,
                BeatmapMd5 = score.BeatmapMd5,
                RulesetId = score.RulesetId,
                Mods = ModFactory.Create(Rulesets.ById(score.RulesetId), score.LegacyMods, score.Mods, null, true),
                MaxCombo = score.MaxCombo,
                Statistics = score.HitResults(),
                Unfinished = !score.Passed,
                StableScoring = true,
            }).ConfigureAwait(false);

            // Only a pass can be the best play that is shown beside lazer's.
            long? converted = score.Passed ? await tryConvertScoreAsync(score).ConfigureAwait(false) : null;

            return new ScoreRating(score, Math.Round(result.Pp, 2), score.RankedMods, converted ?? score.TotalScore);
        }

        /// <returns>The stable score in lazer's scoring.</returns>
        public async Task<long> ConvertScoreAsync(StoredScore score)
        {
            var ruleset = Rulesets.ById(score.RulesetId);
            var file = await Beatmaps.GetAsync(score.BeatmapId, score.BeatmapMd5).ConfigureAwait(false);
            var mods = ModFactory.Create(ruleset, score.LegacyMods, score.Mods, null, true);

            return StandardisedScore.FromStable(file, ruleset, mods, score.HitResults(), score.MaxCombo, score.LegacyTotalScore);
        }

        public async Task StoreConvertedScoresAsync(IReadOnlyCollection<(long Id, long TotalScore)> changes)
        {
            using var connection = await DatabaseAccess.GetConnectionAsync().ConfigureAwait(false);
            using var transaction = changes.Count > 1 ? await connection.BeginTransactionAsync().ConfigureAwait(false) : null;

            await connection.ExecuteAsync("UPDATE scores_new SET total_score = @totalScore WHERE id = @id",
                changes.Select(c => new { totalScore = c.TotalScore, id = c.Id }), transaction).ConfigureAwait(false);

            if (transaction != null)
                await transaction.CommitAsync().ConfigureAwait(false);
        }

        // A score that can't be converted is only left off the overall map leaderboard, which mustn't cost it its pp
        // or hold up its player's totals.
        private async Task<long?> tryConvertScoreAsync(StoredScore score)
        {
            try
            {
                return await ConvertScoreAsync(score).ConfigureAwait(false);
            }
            catch (Exception e)
            {
                Console.WriteLine($"Couldn't convert score ID {score.Id} (mode: {score.RulesetId}) to standardised scoring: {e}");
                return null;
            }
        }

        /// <summary>
        /// Writes rated scores in one commit, then tells the score servers about the stable best plays among them.
        /// </summary>
        public async Task StoreScoresAsync(IReadOnlyCollection<ScoreRating> ratings)
        {
            using (var connection = await DatabaseAccess.GetConnectionAsync().ConfigureAwait(false))
            {
                using var transaction = ratings.Count > 1 ? await connection.BeginTransactionAsync().ConfigureAwait(false) : null;

                await connection.ExecuteAsync("UPDATE scores_new SET pp = @pp, ranked_mods = @rankedMods, total_score = @totalScore WHERE id = @id",
                    ratings.Select(r => new { pp = r.Pp, rankedMods = r.RankedMods, totalScore = r.TotalScore, id = r.Score.Id }), transaction).ConfigureAwait(false);

                if (transaction != null)
                    await transaction.CommitAsync().ConfigureAwait(false);
            }

            foreach (var (score, pp, _, _) in ratings)
            {
                // Only a player's best stable play is cached.
                if (score.Client == Client.Stable && score.Status == 3 && Math.Abs(pp - score.Pp) >= 0.005)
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
                            ["mode_vn"] = score.RulesetId,
                            ["relax"] = score.Variant,
                        }.ToString(Formatting.None)).ConfigureAwait(false);
                    }
                    catch (Exception e) when (e is RedisException or RedisTimeoutException)
                    {
                        Interlocked.Increment(ref unpublished);
                        Console.WriteLine($"Stored the pp of score ID {score.Id} but couldn't publish it: {e.Message}");
                    }
                }

                Console.WriteLine($"Recalculated {score.Client} score ID {score.Id} (mode: {score.RulesetId}) | {score.Pp} -> {pp}");
            }
        }

        private async Task<ScoreRating> rateLazerScoreAsync(StoredScore score, bool restrictOverCap)
        {
            string modList = score.Mods!;
            var mods = ModFactory.FromApiMods(Rulesets.ById(score.RulesetId), JsonConvert.DeserializeObject<APIMod[]>(modList) ?? Array.Empty<APIMod>());
            var statistics = score.HitResults();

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
            bool rankedMods = LazerMods.IsRanked(score.RulesetId, modList);

            // The cap restricts the player and never touches what the play is worth.
            if (restrictOverCap && pp > 0 && await exceedsPpCapAsync(score, pp, rankedMods).ConfigureAwait(false))
                await restrictOverCapAsync(score, pp).ConfigureAwait(false);

            return new ScoreRating(score, pp, rankedMods, score.TotalScore);
        }

        /// <summary>
        /// Settles which of the player's scores on each map is their best, then rebuilds their pp, accuracy and leaderboard places.
        /// </summary>
        /// <param name="beatmapMd5">Settles only this map's best play, for when one score changed. Null settles every map.</param>
        public async Task RecalculateUserAsync(int userId, int mode, int variant, string? beatmapMd5 = null)
        {
            using var connection = await DatabaseAccess.GetConnectionAsync().ConfigureAwait(false);

            await settleBestsAsync(connection, userId, Client.Stable, mode, variant, beatmapMd5).ConfigureAwait(false);

            // The stable boards keep a player who is down to no pp, the others drop them.
            int newPp = await rebuildStableTotalsAsync(connection, userId, mode, variant, keepAtNoPp: true).ConfigureAwait(false);

            await RecalculateOverallUserAsync(userId, mode, variant).ConfigureAwait(false);

            await publishAsync("peppy:update_cached_stats", userId.ToString()).ConfigureAwait(false);

            Console.WriteLine($"Recalculated user {userId} in mode {mode} (rx: {variant}) | pp: {newPp}");
        }

        private async Task<int> rebuildStableTotalsAsync(MySqlConnection connection, int userId, int mode, int variant, bool keepAtNoPp)
        {
            var top = (await connection.QueryAsync<BestPlay>(
                @"SELECT s.pp AS Pp, s.accuracy * 100 AS Accuracy FROM scores_new s INNER JOIN beatmaps b USING(beatmap_md5)
                WHERE s.user_id = @userId AND s.ruleset_id = @mode AND s.variant = @variant AND s.client = 0 AND s.status = 3
                AND b.ranked IN (3, 2) AND b.dodge_the_beat = 0
                ORDER BY s.pp DESC LIMIT 100", new { userId, mode, variant }).ConfigureAwait(false)).ToList();

            // Fewer than the limit means those were all of them.
            int scoreCount = top.Count < 100
                ? top.Count
                : await connection.ExecuteScalarAsync<int>(
                    @"SELECT COUNT(s.id) FROM scores_new s INNER JOIN beatmaps b USING(beatmap_md5)
                    WHERE s.user_id = @userId AND s.ruleset_id = @mode AND s.variant = @variant AND s.client = 0 AND s.status = 3
                    AND b.ranked IN (3, 2) AND b.dodge_the_beat = 0",
                    new { userId, mode, variant }).ConfigureAwait(false);

            int newPp = PerformanceTotals.Weighted(top.Select(p => p.Pp).ToList(), scoreCount);
            float newAccuracy = PerformanceTotals.Accuracy(top.Select(p => p.Accuracy).ToList());

            await storeTotalsAsync(connection, userId, Client.Stable, variant, mode, newPp, newAccuracy, keepAtNoPp).ConfigureAwait(false);

            return newPp;
        }

        /// <summary>
        /// Rebuilds a lazer player's pp and accuracy for a mode and variant from their best play on each ranked map.
        /// </summary>
        /// <param name="beatmapMd5">Settles only this map's best play, for when one score changed. Null settles every map.</param>
        public async Task RecalculateLazerUserAsync(int userId, int mode, int variant, string? beatmapMd5 = null)
        {
            using var connection = await DatabaseAccess.GetConnectionAsync().ConfigureAwait(false);

            await settleBestsAsync(connection, userId, Client.Lazer, mode, variant, beatmapMd5).ConfigureAwait(false);

            int newPp = await rebuildLazerTotalsAsync(connection, userId, mode, variant).ConfigureAwait(false);

            await RecalculateOverallUserAsync(userId, mode, variant).ConfigureAwait(false);

            await publishAsync("peppy:update_cached_stats", userId.ToString()).ConfigureAwait(false);

            Console.WriteLine($"Recalculated lazer user {userId} in mode {mode} (variant: {variant}) | pp: {newPp}");
        }

        private async Task<int> rebuildLazerTotalsAsync(MySqlConnection connection, int userId, int mode, int variant)
        {
            var plays = (await connection.QueryAsync<BestPlay>(
                @"SELECT s.pp AS Pp, s.accuracy AS Accuracy
                FROM scores_new s
                INNER JOIN beatmaps b USING(beatmap_md5)
                WHERE s.user_id = @userId AND s.ruleset_id = @mode AND s.variant = @variant AND s.client = 1 AND s.status = 3
                    AND s.pp > 0 AND b.ranked IN (2, 3)
                ORDER BY s.pp DESC
                LIMIT 1000", new { userId, mode, variant }).ConfigureAwait(false)).ToList();

            var (newPp, accuracy) = PerformanceTotals.Lazer(plays.Select(p => (p.Pp, p.Accuracy)).ToList());

            await storeTotalsAsync(connection, userId, Client.Lazer, variant, mode, newPp, accuracy).ConfigureAwait(false);

            return newPp;
        }

        /// <summary>
        /// Rebuilds a player's stable, lazer and overall totals in every mode and variant. Each client's best plays are settled
        /// first, as scores can be removed without another play on the map taking their place.
        /// </summary>
        public async Task RecalculateOverallUserAsync(int userId)
        {
            using var connection = await DatabaseAccess.GetConnectionAsync().ConfigureAwait(false);

            for (int mode = 0; mode < 4; mode++)
            {
                foreach (int variant in Variants.LazerVariants(mode))
                {
                    foreach (var client in new[] { Client.Stable, Client.Lazer })
                        await settleBestsAsync(connection, userId, client, mode, variant, null).ConfigureAwait(false);

                    // Most players have no pp in most modes, which mustn't put them on those boards.
                    await rebuildStableTotalsAsync(connection, userId, mode, variant, keepAtNoPp: false).ConfigureAwait(false);
                    await rebuildLazerTotalsAsync(connection, userId, mode, variant).ConfigureAwait(false);
                    await RecalculateOverallUserAsync(userId, mode, variant).ConfigureAwait(false);
                }
            }

            await publishAsync("peppy:update_cached_stats", userId.ToString()).ConfigureAwait(false);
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

            var plays = (await connection.QueryAsync<BestPlay>(
                @"SELECT best.pp AS Pp, best.accuracy AS Accuracy FROM (
                    SELECT s.pp, s.accuracy, ROW_NUMBER() OVER (PARTITION BY s.beatmap_md5 ORDER BY s.pp DESC) AS place
                    FROM scores_new s
                    INNER JOIN beatmaps b USING(beatmap_md5)
                    WHERE s.user_id = @userId AND s.ruleset_id = @mode AND s.variant = @variant AND s.status = 3
                        AND s.pp > 0 AND b.ranked IN (2, 3) AND b.dodge_the_beat = 0
                ) best
                WHERE best.place = 1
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
        private async Task storeTotalsAsync(MySqlConnection connection, int userId, Client client, int variant, int mode, int pp, float accuracy, bool keepAtNoPp = false)
        {
            // Stable asks for relax and autopilot in modes that have no row for them, which leaves this nothing to update.
            await connection.ExecuteAsync(
                @"UPDATE user_stats SET pp = @pp, accuracy = @accuracy
                WHERE user_id = @userId AND client = @client AND variant = @variant AND mode = @mode",
                new { pp, accuracy, userId, client, variant, mode }).ConfigureAwait(false);

            string board = $"{Variants.LeaderboardKey(client, variant)}:{Variants.ModeKey(mode)}";

            await placeOnBoardAsync(connection, userId, board, pp, pp > 0 || keepAtNoPp).ConfigureAwait(false);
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
                // A map can be converted to another number of keys, so lazer's other plays on it count too.
                @"SELECT s.client AS Client, b.beatmap_id AS BeatmapId, b.beatmap_md5 AS BeatmapMd5, b.mode <> 3 AS Converted, k.key_count AS MapKeys,
                    CAST(COALESCE(s.legacy_mods, 0) AS SIGNED) AS Mods,
                    IF(s.client = 1 OR JSON_CONTAINS(s.mods->'$[*].acronym', '""CL""'), CAST(s.mods AS CHAR), NULL) AS ModsJson,
                    s.pp AS Pp, s.accuracy * 100 AS Accuracy
                FROM scores_new s
                INNER JOIN beatmaps b USING(beatmap_md5)
                LEFT JOIN mania_keys k ON k.beatmap_md5 = b.beatmap_md5
                WHERE s.user_id = @userId AND s.ruleset_id = 3 AND s.variant = 0 AND s.status >= 2 AND b.ranked IN (2, 3)
                    AND (s.client = 0 AND s.status = 3 OR s.client = 1 AND s.ranked_mods = 1 AND s.pp > 0)",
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
        private static async Task<bool> exceedsPpCapAsync(StoredScore score, double pp, bool rankedMods)
        {
            using var connection = await DatabaseAccess.GetConnectionAsync().ConfigureAwait(false);

            var limit = await connection.QuerySingleOrDefaultAsync<PpLimit>(
                @"SELECT CAST(pp AS DOUBLE) AS Pp, CAST(flashlight_pp AS DOUBLE) AS FlashlightPp FROM pp_limits
                WHERE mode = @mode AND relax = @variant LIMIT 1",
                new { mode = score.RulesetId, variant = score.Variant }).ConfigureAwait(false);

            bool flashlight = JArray.Parse(score.Mods!).Any(m => (string?)m["acronym"] == "FL");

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
        private static async Task<bool> hasPlayWorthAsync(MySqlConnection connection, StoredScore score, double pp)
        {
            var plays = await connection.QueryAsync<(int? Bits, string List)>(
                @"SELECT CAST(s.legacy_mods AS SIGNED), CAST(s.mods AS CHAR) FROM scores_new s
                INNER JOIN beatmaps b ON b.beatmap_md5 = s.beatmap_md5
                WHERE s.user_id = @userId AND s.ruleset_id = @mode AND s.variant = @variant AND s.status IN (2, 3)
                AND s.ranked_mods = 1 AND s.pp >= @pp AND s.id <> @id AND b.ranked IN (2, 3)",
                new { userId = score.UserId, mode = score.RulesetId, variant = score.Variant, id = score.Id, pp }).ConfigureAwait(false);

            return plays.Select(p => p.Bits is { } bits ? ModCombo.OfBits(bits) : ModCombo.OfList(p.List)).Contains(ModCombo.OfList(score.Mods!));
        }

        /// <summary>
        /// Settles which of the player's passes on each map is their best with the client, and converts a stable one that
        /// becomes it.
        /// </summary>
        private async Task settleBestsAsync(MySqlConnection connection, int userId, Client client, int mode, int variant, string? beatmapMd5)
        {
            // A dodge the beat map has its own rule for the best play, which the score servers apply. Between plays worth
            // the same, lazer takes the higher score and both take the older one. A play the player overwrote their best with
            // stands in for everything made before that, for as long as it exists.
            var scores = await connection.QueryAsync<StatusRow>(
                $@"SELECT s.id AS Id, s.beatmap_md5 AS BeatmapMd5, s.status AS Status, s.ranked_mods AS RankedMods,
                    (o.score_id <> s.id AND s.ended_at <= o.created_at AND EXISTS (SELECT 1 FROM scores_new kept WHERE kept.id = o.score_id)) IS TRUE AS Overwritten
                FROM scores_new s
                LEFT JOIN score_overwrites o ON o.user_id = s.user_id AND o.beatmap_md5 = s.beatmap_md5
                    AND o.ruleset_id = s.ruleset_id AND o.variant = s.variant AND o.client = s.client
                WHERE s.user_id = @userId AND s.ruleset_id = @mode AND s.variant = @variant AND s.client = @client AND s.status IN (2, 3)
                AND (@beatmapMd5 IS NULL OR s.beatmap_md5 = @beatmapMd5)
                AND NOT EXISTS (SELECT 1 FROM beatmaps b WHERE b.beatmap_md5 = s.beatmap_md5 AND b.dodge_the_beat = 1)
                ORDER BY s.beatmap_md5, s.ranked_mods DESC, Overwritten, s.pp DESC, {(client == Client.Lazer ? "s.total_score DESC, " : string.Empty)}s.id",
                new { userId, client, mode, variant, beatmapMd5 }).ConfigureAwait(false);

            var bests = new List<long>();
            var others = new List<long>();

            foreach (var onMap in scores.GroupBy(s => s.BeatmapMd5))
            {
                foreach (var (score, index) in onMap.Select((s, i) => (s, i)))
                {
                    int status = index == 0 && score.RankedMods ? 3 : 2;

                    if (score.Status != status)
                        (status == 3 ? bests : others).Add(score.Id);
                }
            }

            if (bests.Count == 0 && others.Count == 0)
                return;

            using (var transaction = await connection.BeginTransactionAsync().ConfigureAwait(false))
            {
                foreach (var ids in bests.Chunk(status_batch_size))
                    await connection.ExecuteAsync("UPDATE scores_new SET status = 3 WHERE id IN @ids", new { ids }, transaction).ConfigureAwait(false);

                foreach (var ids in others.Chunk(status_batch_size))
                    await connection.ExecuteAsync("UPDATE scores_new SET status = 2 WHERE id IN @ids", new { ids }, transaction).ConfigureAwait(false);

                await transaction.CommitAsync().ConfigureAwait(false);
            }

            if (client == Client.Stable && bests.Count > 0)
                await convertNewBestsAsync(connection, bests).ConfigureAwait(false);
        }

        private async Task convertNewBestsAsync(MySqlConnection connection, IReadOnlyCollection<long> ids)
        {
            var unconverted = await connection.QueryAsync<StoredScore>(
                $"{StoredScore.SELECT} WHERE s.id IN @ids AND s.total_score IS NULL", new { ids }).ConfigureAwait(false);

            foreach (var score in unconverted)
            {
                if (await tryConvertScoreAsync(score).ConfigureAwait(false) is { } totalScore)
                    await StoreConvertedScoresAsync(new[] { (score.Id, totalScore) }).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// Restricts the player as stable's score server does for a play over the pp cap, and takes them off every leaderboard.
        /// </summary>
        private async Task restrictOverCapAsync(StoredScore score, double pp)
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
            string detail = $"Performance queue: The user submitted a lazer score with PP higher than the PP cap. {song} +{score.ModAcronyms()} ({pp:F2}pp) ID: {score.Id}";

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

            public int Status { get; set; }

            public bool RankedMods { get; set; }
        }

        private sealed class BestPlay
        {
            public double Pp { get; set; }

            public double Accuracy { get; set; }
        }
    }
}
