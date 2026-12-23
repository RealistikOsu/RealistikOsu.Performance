using System;
using System.Collections.Generic;

namespace RealistikOsu.Performance.Data
{
    /// <summary>
    /// The variants are told apart by a number: 0 vanilla, 1 relax and 2 autopilot.
    /// Each has its own stable scores table and Redis leaderboards.
    /// </summary>
    public static class Variants
    {
        public const int RELAX_BIT = 1 << 7;
        public const int AUTOPILOT_BIT = 1 << 13;

        public const string LAZER_SCORES_TABLE = "lazer_scores";

        public static int OfMods(int mods) => (mods & RELAX_BIT) > 0 ? 1 : (mods & AUTOPILOT_BIT) > 0 ? 2 : 0;

        public static string ScoresTable(int rx) => rx switch
        {
            0 => "scores",
            1 => "scores_relax",
            2 => "scores_ap",
            _ => throw new ArgumentOutOfRangeException(nameof(rx), rx, null),
        };

        /// <summary>
        /// The only way a table name from outside, like a queue item, gets into SQL.
        /// </summary>
        public static int RxOfScoresTable(string table) => table switch
        {
            "scores" => 0,
            "scores_relax" => 1,
            "scores_ap" => 2,
            _ => throw new ArgumentException($"Unknown scores table '{table}'.", nameof(table)),
        };

        public static string LeaderboardKey(Client client, int variant)
        {
            string board = client switch
            {
                Client.Stable => "ripple:leaderboard",
                Client.Lazer => "ripple:leaderboard_lazer",
                Client.Overall => "ripple:leaderboard_all",
                _ => throw new ArgumentOutOfRangeException(nameof(client), client, null),
            };

            return variant switch
            {
                0 => board,
                1 => $"{board}_relax",
                2 => $"{board}_ap",
                _ => throw new ArgumentOutOfRangeException(nameof(variant), variant, null),
            };
        }

        /// <summary>
        /// The board of the mania plays set with one number of keys.
        /// </summary>
        public static string ManiaKeysLeaderboard(Client client, int keys) => $"{LeaderboardKey(client, 0)}:{ModeKey(3)}_{keys}k";

        /// <summary>
        /// Every global and country leaderboard a player can be on, for taking a restricted player off all of them.
        /// </summary>
        public static IEnumerable<string> AllLeaderboards(string country)
        {
            foreach (var client in Enum.GetValues<Client>())
            {
                for (int variant = 0; variant < 3; variant++)
                {
                    for (int mode = 0; mode < 4; mode++)
                    {
                        string board = $"{LeaderboardKey(client, variant)}:{ModeKey(mode)}";
                        yield return board;
                        yield return $"{board}:{country.ToLowerInvariant()}";
                    }
                }

                foreach (int keys in ManiaKeys.Ranked)
                {
                    string board = ManiaKeysLeaderboard(client, keys);
                    yield return board;
                    yield return $"{board}:{country.ToLowerInvariant()}";
                }
            }
        }

        /// <summary>
        /// How a mode is named at the end of a leaderboard key.
        /// </summary>
        public static string ModeKey(int mode) => mode switch
        {
            0 => "std",
            1 => "taiko",
            2 => "ctb",
            3 => "mania",
            _ => throw new ArgumentOutOfRangeException(nameof(mode), mode, null),
        };

        /// <summary>
        /// The variants that have a board in the mode, matching the stable boards that exist for it.
        /// </summary>
        public static int[] LazerVariants(int mode) => mode switch
        {
            0 => new[] { 0, 1, 2 },
            1 or 2 => new[] { 0, 1 },
            _ => new[] { 0 },
        };
    }
}
