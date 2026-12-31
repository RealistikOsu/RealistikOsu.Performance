using System.Linq;
using Microsoft.AspNetCore.Http;

namespace RealistikOsu.Performance.Api
{
    /// <summary>How many plays one request from outside may ask for. Our own services send whole sets at once.</summary>
    public static class PublicLimit
    {
        public const int MAX_PLAYS = 10;

        // The edge puts these on everything it forwards, and services calling each other directly send none of them.
        private static readonly string[] edge_headers = { "X-Forwarded-For", "X-Real-IP", "CF-Connecting-IP" };

        public static bool Allows(HttpRequest request, int plays)
            => plays <= MAX_PLAYS || !edge_headers.Any(request.Headers.ContainsKey);
    }
}
