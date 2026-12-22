using System.Threading;
using NUnit.Framework;
using PurrNet.Transports;
using UnityEngine;

namespace PurrNet.Tests
{
    public sealed class PurrTransportRelayRoomTests
    {
        [Test]
        public void CancellingServerRequestsAlsoCancelsReentrantRequestsButKeepsClient()
        {
            var room = new PurrTransport.RelayRoom();
            using var server = new CancellationTokenSource();
            using var client = new CancellationTokenSource();
            using var nested = new CancellationTokenSource();
            using var registration = server.Token.Register(() => room.Track(nested, true));
            room.Track(server, true);
            room.Track(client, false);

            room.CancelRequests(true);
            Assert.IsTrue(nested.IsCancellationRequested);
            Assert.IsFalse(client.IsCancellationRequested);
            room.CancelRequests(false);
            Assert.IsTrue(client.IsCancellationRequested);
        }

        [Test]
        public void RetryKeepsPreparedHostUntilRelayConfirmsIt()
        {
            var go = new GameObject("Prepared relay host");
            go.SetActive(false);
            try
            {
                var transport = go.AddComponent<PurrTransport>();
                var room = new PurrTransport.RelayRoom();
                room.Prepare(new RelayServer { host = "promoted" },
                    new HostJoinInfo { roomName = "relay-room" }, "local-room");

                Assert.IsTrue(room.TryUsePreparedHost(transport));
                Assert.AreEqual("promoted", transport.host);
                Assert.AreEqual("local-room", transport.roomName);
                Assert.AreEqual("relay-room", room.NameOr(null));
                Assert.IsTrue(room.TryUsePreparedHost(transport));
                room.HostAuthenticated();
                Assert.IsFalse(room.TryUsePreparedHost(transport));
            }
            finally
            {
                Object.Destroy(go);
            }
        }

        [Test]
        public void CancelledAllocationCannotReplaceANewerListenOrAnotherRoom()
        {
            var go = new GameObject("Cancelled relay allocation");
            go.SetActive(false);
            try
            {
                var transport = go.AddComponent<PurrTransport>();
                transport.SetServer(new RelayServer { host = "server" });
                transport.roomName = "game";
                transport.projectKey = "project";
                var room = new PurrTransport.RelayRoom();
                var first = room.BeginListen();
                var second = room.BeginListen();
                var info = new HostJoinInfo { hasMigrationGeneration = true, migrationGeneration = 42 };
                const string key = "server|game|project";

                room.RememberCancelledAllocation(transport, first, key, info);
                room.RememberCancelledAllocation(transport, second, "server|other|project", info);
                Assert.IsFalse(room.CanReuse(key));
                Assert.IsNull(room.generation);

                room.RememberCancelledAllocation(transport, second, key, info);
                Assert.IsTrue(room.CanReuse(key));
                Assert.AreEqual(42, room.generation);
                room.RememberJoin(new ClientJoinInfo(), "legacy-room");
                Assert.IsNull(room.generation);
                Assert.AreEqual("legacy-room", room.NameOr(null));
            }
            finally
            {
                Object.Destroy(go);
            }
        }
    }
}
