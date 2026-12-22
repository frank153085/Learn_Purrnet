using System.Collections.Generic;
using System.Net;
using NUnit.Framework;
using PurrNet.Transports;
using UnityEngine;

namespace PurrNet.Tests
{
    public sealed class PurrTransportRelayChannelTests
    {
        [Test]
        public void ReentrantHostStopKeepsClientChannelAndSuppressesDuplicateNotifications()
        {
            var go = new GameObject("Offline relay channel test");
            go.SetActive(false);
            try
            {
                var transport = go.AddComponent<PurrTransport>();
                var host = new PurrTransport.RelayChannel(true);
                var client = new PurrTransport.RelayChannel(false);
                host.Open(transport);
                client.Open(transport);
                var clientSocket = client.web;
                Assert.AreNotSame(host.web, clientSocket);

                var changes = new List<(bool, ConnectionState)>();
                transport.onConnectionState += (state, asServer) =>
                {
                    var channel = asServer ? host : client;
                    changes.Add((asServer, channel.state));
                    if (asServer && state == ConnectionState.Connected)
                    {
                        host.Close(transport);
                        host.FinishDisconnect(transport);
                    }
                };

                client.SetState(transport, ConnectionState.Connecting);
                client.SetState(transport, ConnectionState.Connecting);
                host.SetState(transport, ConnectionState.Connected);
                host.FinishDisconnect(transport);
                Assert.IsNull(host.web);
                Assert.AreSame(clientSocket, client.web);
                Assert.AreEqual(ConnectionState.Connecting, client.state);
                CollectionAssert.AreEqual(new[]
                {
                    (false, ConnectionState.Connecting),
                    (true, ConnectionState.Connected),
                    (true, ConnectionState.Disconnecting),
                    (true, ConnectionState.Disconnected)
                }, changes);
                client.Close(transport);
                client.FinishDisconnect(transport);
            }
            finally
            {
                Object.Destroy(go);
            }
        }

        [Test]
        public void UdpRelaySelectsFirstIPv4AndFallsBackToAny()
        {
            var addresses = new[] { IPAddress.IPv6Loopback, IPAddress.Loopback, IPAddress.Broadcast };
            Assert.AreEqual(IPAddress.Loopback, PurrTransport.RelayChannel.SelectIPv4(addresses));
            Assert.AreEqual(IPAddress.Any, PurrTransport.RelayChannel.SelectIPv4(new[] { IPAddress.IPv6Loopback }));
        }
    }
}
