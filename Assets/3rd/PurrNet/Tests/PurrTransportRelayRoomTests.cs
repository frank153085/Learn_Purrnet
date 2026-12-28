using System.Threading;
using NUnit.Framework;
using PurrNet.Transports;
using UnityEngine;

namespace PurrNet.Tests
{
    public sealed class PurrTransportRelayRoomTests
    {
        [Test]
        public void RepeatedDiscoveryKeepsTheManualRoomUntilTheUserReplacesIt()
        {
            var rooms = new PurrTransport.DiscoveryRooms();
            string current = "manual";
            Assert.IsNull(rooms.BeginDiscovery(current));
            rooms.AcceptLookup(ref current, "first", true);
            Assert.AreEqual("first", rooms.BeginDiscovery(current));
            rooms.AcceptLookup(ref current, "second", true);
            Assert.AreEqual("second", rooms.BeginDiscovery(current));
            Assert.AreEqual("manual", rooms.ClientFallback(ref current, () => true));
            Assert.AreEqual("manual", current);
            Assert.IsNull(rooms.BeginDiscovery(current));

            rooms.AcceptLookup(ref current, "third", true);
            current = "replacement";
            Assert.AreEqual("third", rooms.BeginDiscovery(current));
            Assert.AreEqual("replacement", rooms.ClientFallback(ref current, () => true));
            Assert.AreEqual("replacement", current);
        }

        [Test]
        public void CancelledLookupReturnsItsAnswerWithoutReplacingTheActiveRoom()
        {
            var rooms = new PurrTransport.DiscoveryRooms();
            string current = "manual";
            rooms.BeginDiscovery(current);
            rooms.AcceptLookup(ref current, "active", true);
            Assert.AreEqual("late", rooms.AcceptLookup(ref current, "late", false));
            Assert.AreEqual("manual", rooms.ClientFallback(ref current, () => false));
            Assert.AreEqual("active", current);
            Assert.AreEqual("active", rooms.BeginDiscovery(current));
        }

        [Test]
        public void AHostCanOnlyRestoreTheManualNameForItsCurrentAnnouncement()
        {
            var rooms = new PurrTransport.DiscoveryRooms();
            using var active = new CancellationTokenSource();
            using var cancelled = new CancellationTokenSource();
            cancelled.Cancel();
            string current = "manual";
            string first = rooms.CreateHostRoom(ref current);
            string second = rooms.CreateHostRoom(ref current);
            Assert.AreNotEqual(first, second);
            Assert.AreEqual(first, rooms.HostFallback(ref current, first, active));
            Assert.AreEqual(second, rooms.HostFallback(ref current, second, cancelled));
            Assert.AreEqual(second, current);
            Assert.AreEqual("manual", rooms.HostFallback(ref current, second, active));
            Assert.AreEqual("manual", current);
            Assert.IsNull(rooms.BeginDiscovery(current));
        }

        [Test]
        public void NoManualRoomLeavesTheGeneratedNameIntact()
        {
            var rooms = new PurrTransport.DiscoveryRooms();
            string current = string.Empty;
            string announced = rooms.CreateHostRoom(ref current);
            using var active = new CancellationTokenSource();
            Assert.IsFalse(rooms.hasFallback);
            Assert.AreEqual(announced, rooms.HostFallback(ref current, announced, active));
            Assert.AreEqual(announced, current);
        }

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
                Assert.IsTrue(room.CanReuse($"promoted|local-room|{transport.projectKey}"));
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

                room.RememberAllocation(transport, first, key, info, cancelled: true);
                room.RememberAllocation(transport, first, key, info, cancelled: false);
                room.RememberAllocation(transport, second, "server|other|project", info, cancelled: true);
                Assert.IsFalse(room.CanReuse(key));
                Assert.IsNull(room.generation);

                room.RememberAllocation(transport, second, key, info, cancelled: true);
                Assert.IsTrue(room.CanReuse(key));
                Assert.AreEqual(42, room.generation);

                var active = new HostJoinInfo
                    { secret = "active", hasMigrationGeneration = true, migrationGeneration = 43 };
                room.RememberAllocation(transport, room.BeginListen(), key, active, cancelled: false);
                room.RememberAllocation(transport, second, key, info, cancelled: true);
                Assert.AreEqual("active", room.host.secret);
                Assert.AreEqual(43, room.generation);

                transport.SimulationState(ConnectionState.Connecting);
                room.RememberJoin(new ClientJoinInfo(), "legacy-room");
                room.RememberAllocation(transport, room.BeginListen(), key, info, cancelled: true);
                Assert.IsTrue(room.CanReuse(key));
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
