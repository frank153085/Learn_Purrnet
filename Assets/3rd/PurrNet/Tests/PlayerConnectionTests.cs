using System.Collections.Generic;
using NUnit.Framework;
using PurrNet.Modules;
using PurrNet.Packing;
using PurrNet.Transports;
using PurrNet.Utils;
using UnityEngine;
using Object = UnityEngine.Object;

namespace PurrNet.Tests
{
    public sealed class PlayerConnectionTests
    {
        private static readonly PlayerID A = new(11, false);
        private static readonly PlayerID B = new(12, false);
        private static readonly Connection First = new(1);
        private static readonly Connection Replacement = new(2);

        private GameObject _go;
        private BroadcastModule _broadcast;
        private PlayersManager _players;
        private bool _promoted;

        [OneTimeSetUp]
        public void RegisterPackers() => NetworkManager.CallAllRegisters();

        [SetUp]
        public void SetUp()
        {
            _go = new GameObject("Player connection tests");
            _go.SetActive(false);
            var transport = _go.AddComponent<LocalTransport>();
            var manager = _go.AddComponent<NetworkManager>();
            manager.transport = transport;
            _broadcast = new BroadcastModule(manager, false);
            var cookies = new CookiesModule(CookieScope.LiveWithConnection, false);
            var auth = new AuthModule(manager, _broadcast, cookies);
            _players = new PlayersManager(manager, auth, _broadcast);
            _players.Enable(false);
            _promoted = false;
        }

        [TearDown]
        public void TearDown()
        {
            _players.Disable(_promoted);
            _broadcast.Disable(_promoted);
            Object.DestroyImmediate(_go);
        }

        // Exercise the same client message handlers used for a snapshot or a live join.
        private void Receive<T>(T message)
        {
            using var data = BitPackerPool.Get();
            Packer<uint>.Write(data, Hasher.GetStableHashU32<T>());
            Packer<T>.Write(data, message);
            _broadcast.OnDataReceived(default, data.ToByteData(), false);
        }

        private void Join(PlayerID player, Connection connection) =>
            Receive(new PlayerJoinedEvent(player, connection, null, null));

        private void Promote()
        {
            _players.PromoteToServerModule();
            _broadcast.PromoteToServerModule();
            _promoted = true;
        }

        [Test]
        public void ReplacementKeepsJoinOrderAndRetiresOnlyTheOldConnection()
        {
            var view = _players.players;
            var joins = new List<(PlayerID player, bool reconnect, Connection connection)>();
            _players.onPlayerJoined += (player, reconnect, _) =>
            {
                _players.TryGetConnection(player, out var connection);
                joins.Add((player, reconnect, connection));
            };

            Join(A, First);
            Join(B, First); // A live connection cannot be claimed by a second player.
            Join(B, new Connection(3));
            Join(A, Replacement);
            Join(A, Replacement);

            CollectionAssert.AreEqual(new[] { (A, false, First), (B, false, new Connection(3)),
                (A, true, Replacement) }, joins);
            CollectionAssert.AreEqual(new[] { A, B }, view);
            Assert.IsFalse(_players.TryGetPlayer(First, out _));
            Assert.IsTrue(_players.TryGetPlayer(Replacement, out var player));
            Assert.AreEqual(A, player);

            Promote();
            _players.OnDisconnected(First, true);
            Assert.IsTrue(_players.TryGetConnection(A, out var active));
            Assert.AreEqual(Replacement, active);
            CollectionAssert.AreEqual(new[] { A, B }, view);
        }

        [TestCase(false)]
        [TestCase(true)]
        public void LeavingExposesBothMappingsOnlyDuringThePreLeaveCallback(bool byConnection)
        {
            Join(A, First);
            if (byConnection)
                Promote();

            var steps = new List<(string phase, bool server, bool listed, bool forward, bool reverse)>();
            void Record(string phase, PlayerID player, bool server) =>
                steps.Add((phase, server, _players.IsValidPlayer(player),
                    _players.TryGetConnection(player, out var conn) && conn == First,
                    _players.TryGetPlayer(First, out var found) && found == player));

            _players.onPrePlayerLeft += (player, server) => Record("pre", player, server);
            _players.onPlayerLeft += (player, server) => Record("left", player, server);
            _players.onPostPlayerLeft += (player, server) => Record("post", player, server);
            if (byConnection)
            {
                _players.OnDisconnected(First, true);
                _players.OnDisconnected(First, true);
            }
            else Receive(new PlayerLeftEvent(A));

            CollectionAssert.AreEqual(new[]
            {
                ("pre", byConnection, true, true, true),
                ("left", byConnection, false, false, false),
                ("post", byConnection, false, false, false)
            }, steps);
            Assert.IsFalse(_players.IsPlayerConnected(A));
        }

        [Test]
        public void TransferRemovesPlayersInReverseOrderAndKeepsReconnectHistory()
        {
            var bot = new PlayerID(13, true);
            Receive(new ServerLoginResponse(A, new NetworkID(1, A)));
            Join(A, First);
            Join(B, Replacement);
            Join(bot, default);
            Assert.IsTrue(_players.IsValidPlayer(bot));
            Assert.IsFalse(_players.IsPlayerConnected(bot));
            Assert.IsFalse(_players.TryGetConnection(bot, out _));

            var left = new List<PlayerID>();
            _players.onPlayerLeft += (player, _) => left.Add(player);
            _players.TransferToNewServer();
            CollectionAssert.AreEqual(new[] { bot, B, A }, left);
            CollectionAssert.AreEqual(new[] { B }, _players.carriedPlayers);
            Assert.IsEmpty(_players.players);
            Assert.IsFalse(_players.TryGetPlayer(First, out _));
            Assert.IsFalse(_players.TryGetPlayer(Replacement, out _));

            bool reconnected = false;
            _players.onPlayerJoined += (_, reconnect, _) => reconnected = reconnect;
            Join(B, First);
            Assert.IsTrue(reconnected);
            Assert.IsEmpty(_players.carriedPlayers);
        }

        [Test]
        public void PromotedLocalPlayerKeepsSeatAndCookieWhileOldConnectionIsDetached()
        {
            Receive(new ServerLoginResponse(A, new NetworkID(9, A), "fixture-cookie"));
            Join(A, First);
            var left = new List<PlayerID>();
            _players.onPlayerLeft += (player, _) => left.Add(player);
            Promote();
            _players.PostPromoteToServerModule();
            _players.OnDisconnected(First, true);

            Assert.AreEqual("fixture-cookie", _players.promotedLocalCookie);
            Assert.IsNull(_players.localPlayerId);
            Assert.IsTrue(_players.IsValidPlayer(A));
            Assert.IsFalse(_players.IsPlayerConnected(A));
            Assert.IsFalse(_players.TryGetPlayer(First, out _));
            Assert.IsEmpty(left);
        }
    }
}
