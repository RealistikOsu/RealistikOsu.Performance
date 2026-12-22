using System;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;

namespace RealistikOsu.Performance
{
    /// <summary>
    /// Passes metrics from this process on to the Datadog agent. The DogStatsD client looks the agent up only once, and the
    /// queue library keeps its client to itself, so metrics would be lost whenever the agent's container changes address.
    /// </summary>
    public sealed class StatsdRelay : IDisposable
    {
        private readonly UdpClient receiver = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        private readonly UdpClient sender = new UdpClient(AddressFamily.InterNetwork);
        private readonly CancellationTokenSource stopping = new CancellationTokenSource();
        private readonly Func<Task<IPEndPoint>> resolve;
        private readonly TimeSpan resolveEvery;

        private IPEndPoint? agent;
        private DateTime nextResolve = DateTime.MinValue;

        public int Port => ((IPEndPoint)receiver.Client.LocalEndPoint!).Port;

        internal StatsdRelay(Func<Task<IPEndPoint>> resolve, TimeSpan resolveEvery)
        {
            this.resolve = resolve;
            this.resolveEvery = resolveEvery;
            _ = forwardAsync();
        }

        /// <summary>
        /// Points every DogStatsD client made after this at a relay. Null while metrics are off.
        /// </summary>
        public static StatsdRelay? Start()
        {
            if (string.IsNullOrEmpty(Settings.StatsdHost))
                return null;

            var relay = new StatsdRelay(resolveAgentAsync, TimeSpan.FromMinutes(1));
            Environment.SetEnvironmentVariable("DD_AGENT_HOST", IPAddress.Loopback.ToString());
            Environment.SetEnvironmentVariable("DD_DOGSTATSD_PORT", relay.Port.ToString());
            return relay;
        }

        private static async Task<IPEndPoint> resolveAgentAsync()
        {
            var addresses = await Dns.GetHostAddressesAsync(Settings.StatsdHost, AddressFamily.InterNetwork).ConfigureAwait(false);
            return new IPEndPoint(addresses.First(), Settings.StatsdPort);
        }

        private async Task forwardAsync()
        {
            while (!stopping.IsCancellationRequested)
            {
                try
                {
                    var packet = await receiver.ReceiveAsync(stopping.Token).ConfigureAwait(false);
                    await updateAgentAsync().ConfigureAwait(false);

                    if (agent != null)
                        await sender.SendAsync(packet.Buffer, agent, stopping.Token).ConfigureAwait(false);
                }
                catch (SocketException)
                {
                    // The agent being down is not worth a log line per packet.
                }
                catch (OperationCanceledException)
                {
                    return;
                }
            }
        }

        private async Task updateAgentAsync()
        {
            if (DateTime.UtcNow < nextResolve)
                return;

            nextResolve = DateTime.UtcNow + resolveEvery;

            try
            {
                agent = await resolve().ConfigureAwait(false);
            }
            catch (SocketException)
            {
                // Not up right now. Keep the last address and try again next time.
            }
        }

        public void Dispose()
        {
            stopping.Cancel();
            receiver.Dispose();
            sender.Dispose();
        }
    }
}
