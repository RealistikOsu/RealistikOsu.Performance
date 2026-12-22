using System;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;

namespace RealistikOsu.Performance.Tests
{
    [TestFixture]
    public class StatsdRelayTest
    {
        [Test]
        public async Task FollowsTheAgentToItsNewAddress()
        {
            using var before = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
            using var after = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
            using var client = new UdpClient();
            var agent = before;

            using var relay = new StatsdRelay(() => Task.FromResult((IPEndPoint)agent.Client.LocalEndPoint!), TimeSpan.Zero);

            await client.SendAsync(Encoding.UTF8.GetBytes("first:1|c"), "127.0.0.1", relay.Port);
            Assert.That(await receive(before), Is.EqualTo("first:1|c"));

            agent = after;
            await client.SendAsync(Encoding.UTF8.GetBytes("second:1|c"), "127.0.0.1", relay.Port);
            Assert.That(await receive(after), Is.EqualTo("second:1|c"));
        }

        [Test]
        public async Task KeepsTheLastAddressWhenTheLookupFails()
        {
            using var agent = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
            using var client = new UdpClient();
            bool found = true;

            using var relay = new StatsdRelay(
                () => found ? Task.FromResult((IPEndPoint)agent.Client.LocalEndPoint!) : throw new SocketException((int)SocketError.HostNotFound),
                TimeSpan.Zero);

            await client.SendAsync(Encoding.UTF8.GetBytes("first:1|c"), "127.0.0.1", relay.Port);
            Assert.That(await receive(agent), Is.EqualTo("first:1|c"));

            found = false;
            await client.SendAsync(Encoding.UTF8.GetBytes("second:1|c"), "127.0.0.1", relay.Port);
            Assert.That(await receive(agent), Is.EqualTo("second:1|c"));
        }

        private static async Task<string> receive(UdpClient agent)
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            var packet = await agent.ReceiveAsync(timeout.Token);
            return Encoding.UTF8.GetString(packet.Buffer);
        }
    }
}
