using System;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using osu.Server.QueueProcessor;
using RealistikOsu.Performance.Api;
using RealistikOsu.Performance.Beatmaps;
using RealistikOsu.Performance.Calculation;
using RealistikOsu.Performance.Queue;
using RealistikOsu.Performance.Recalc;
using StackExchange.Redis;

namespace RealistikOsu.Performance
{
    public static class Program
    {
        public static async Task<int> Main(string[] args)
        {
            Settings.MapLegacyEnvironment();

            string? component = Environment.GetEnvironmentVariable("APP_COMPONENT");

            if (string.IsNullOrEmpty(component))
            {
                component = args.FirstOrDefault();
                args = args.Skip(1).ToArray();
            }

            using var cancellation = new CancellationTokenSource();

            Console.CancelKeyPress += (_, e) =>
            {
                Console.WriteLine("Cancellation requested!");
                cancellation.Cancel();
                e.Cancel = true;
            };

            using var beatmaps = new BeatmapFiles(Settings.BeatmapsPath, Settings.BeatmapBaseUrl, Settings.ParsedBeatmapBytes);
            using var difficulty = new DifficultyCache(shareThroughRedis(), Settings.DifficultyCacheEntries, Settings.DifficultyRedisTtl);
            var calculator = new PlayCalculator(beatmaps, difficulty);

            switch (component)
            {
                case "api":
                    {
                        using var relay = StatsdRelay.Start();
                        await ApiHost.RunAsync(calculator).ConfigureAwait(false);
                        return 0;
                    }

                case "queue":
                    {
                        // Without this a redeploy kills the worker with scores already taken off the queue.
                        using var terminate = PosixSignalRegistration.Create(PosixSignal.SIGTERM, context =>
                        {
                            context.Cancel = true;
                            cancellation.Cancel();
                        });

                        using var relay = StatsdRelay.Start();
                        var queue = new ScoreQueueProcessor(createRecalculator(calculator, beatmaps));
                        var unrated = new UnratedScores(queue).RunAsync(cancellation.Token);
                        queue.Run(cancellation.Token);
                        await unrated.ConfigureAwait(false);
                        return 0;
                    }

                case "deploy":
                    await RecalcCommands.DeployAsync(createRecalculator(calculator, beatmaps), args).ConfigureAwait(false);
                    return 0;

                case "lazer_deploy":
                    await RecalcCommands.LazerDeployAsync(createRecalculator(calculator, beatmaps), args).ConfigureAwait(false);
                    return 0;

                case "overall_deploy":
                    await RecalcCommands.OverallDeployAsync(createRecalculator(calculator, beatmaps)).ConfigureAwait(false);
                    return 0;

                case "mania_keys_deploy":
                    await RecalcCommands.ManiaKeysDeployAsync(createRecalculator(calculator, beatmaps)).ConfigureAwait(false);
                    return 0;

                case "recalc":
                    await RecalcCommands.RecalcUserAsync(createRecalculator(calculator, beatmaps), args).ConfigureAwait(false);
                    return 0;

                case "recalc_zero":
                    await RecalcCommands.RecalcZeroAsync(createRecalculator(calculator, beatmaps), args).ConfigureAwait(false);
                    return 0;

                default:
                    Console.Error.WriteLine($"unknown app component '{component}', expected api, queue, deploy, lazer_deploy, overall_deploy, mania_keys_deploy, recalc or recalc_zero");
                    return 1;
            }
        }

        // The cache works from memory alone, so a Redis that can't be reached only costs the sharing between instances.
        private static IDatabase? shareThroughRedis()
        {
            try
            {
                return RedisAccess.GetConnection().GetDatabase();
            }
            catch (RedisConnectionException e)
            {
                Console.WriteLine($"Redis is unreachable, difficulty attributes won't be shared: {e.Message}");
                return null;
            }
        }

        private static ScoreRecalculator createRecalculator(PlayCalculator calculator, BeatmapFiles beatmaps) =>
            new ScoreRecalculator(calculator, beatmaps, RedisAccess.GetConnection());
    }
}
