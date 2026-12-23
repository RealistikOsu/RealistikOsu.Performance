using System;

namespace RealistikOsu.Performance.Data
{
    /// <summary>
    /// What decides whether a player is shown on the leaderboards.
    /// </summary>
    public class BoardPlayer
    {
        private const int pending_verification = 1 << 20;

        public string Country { get; set; } = string.Empty;

        public long Privileges { get; set; }

        public long LatestActivity { get; set; }

        public bool IsRestricted => (Privileges & 1) == 0;

        /// <summary>
        /// The cron takes these players off the boards every half an hour by the same rule. Logging in or playing brings them back.
        /// </summary>
        public bool IsInactive(DateTimeOffset now) =>
            LatestActivity < now.AddDays(-60).ToUnixTimeSeconds() && (Privileges & pending_verification) == 0;
    }
}
