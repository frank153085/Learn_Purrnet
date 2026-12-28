using System;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Text;
using NUnit.Framework;
using PurrNet.Authentication;
using PurrNet.Modules;
using PurrNet.Packing;
using PurrNet.Transports;
using PurrNet.Utils;
using UnityEngine;
using Object = UnityEngine.Object;

namespace PurrNet.Tests
{
    public sealed partial class PlayersManagerReconnectTests
    {
        private static readonly PlayerID Local = new(11, false);
        private static readonly PlayerID Peer = new(12, false);
        private static readonly PlayerID Other = new(13, false);
        private static readonly Connection First = new(1);
        private static readonly Connection Second = new(2);

        private GameObject _go;
        private BroadcastModule _broadcast;
        private AuthModule _auth;
        private PlayersManager _players;
        private bool _server;

        [OneTimeSetUp]
        public void RegisterPackers() => NetworkManager.CallAllRegisters();

        [SetUp]
        public void SetUp()
        {
            _go = new GameObject("Offline player reconnect");
            _go.SetActive(false);
            var transport = _go.AddComponent<LocalTransport>();
            var manager = _go.AddComponent<NetworkManager>();
            manager.transport = transport;
            _broadcast = new BroadcastModule(manager, false);
            _auth = new AuthModule(manager, _broadcast, new CookiesModule(CookieScope.LiveWithConnection, false));
            _players = new PlayersManager(manager, _auth, _broadcast);
            _auth.SetPlayerModule(_players);
            _players.Enable(false);
            _server = false;
        }

        [TearDown]
        public void TearDown()
        {
            _players.Disable(_server);
            if (_server) _auth.Disable(true);
            _broadcast.Disable(_server);
            Object.DestroyImmediate(_go);
        }

        private void Receive<T>(T message, Connection connection = default)
        {
            using var data = BitPackerPool.Get();
            Packer<uint>.Write(data, Hasher.GetStableHashU32<T>());
            Packer<T>.Write(data, message);
            _broadcast.OnDataReceived(connection, data.ToByteData(), _server);
        }

        // Peers receive a hash in the join event and only present their cookie on login.
        private void JoinPeer(PlayerID player, Connection connection, string cookie)
        {
            using var sha = SHA256.Create();
            string hash = Convert.ToBase64String(sha.ComputeHash(Encoding.UTF8.GetBytes(cookie)));
            Receive(new PlayerJoinedEvent(player, connection, null, hash));
            Assert.IsFalse(_players.TryGetCookie(player, out _));
        }

        private void Promote()
        {
            _broadcast.PromoteToServerModule();
            _auth.PromoteToServerModule();
            _players.PromoteToServerModule();
            _server = true;
            _players.PostPromoteToServerModule();
        }

        private PlayerID Login(Connection connection, string cookie)
        {
            _players.OnConnected(connection, true);
            _auth.OnConnected(connection, true);
            Receive(new AuthenticationRequest { cookie = cookie, version = NetworkManager.version ?? "v?" }, connection);
            Assert.IsTrue(_players.TryGetAuthenticatedPlayer(connection, out var player));
            Assert.IsTrue(_players.TryGetCookie(player, out var restored));
            Assert.AreEqual(cookie, restored);
            return player;
        }

        private void Disconnect(Connection connection)
        {
            _auth.OnDisconnected(connection, true);
            _players.OnDisconnected(connection, true);
        }

        [TestCase(false)]
        [TestCase(true)]
        public void ReconnectRetainsIdentityAndIgnoresLateDisconnectOfOldConnection(bool replaceWhileOnline)
        {
            Promote();
            var joins = new List<(PlayerID, bool)>();
            var leaves = new List<PlayerID>();
            _players.onPlayerJoined += (player, reconnect, _) => joins.Add((player, reconnect));
            _players.onPlayerLeft += (player, _) => leaves.Add(player);

            var original = Login(First, "session-one");
            if (!replaceWhileOnline)
                Disconnect(First);
            Assert.AreEqual(original, Login(Second, "session-one"));
            Disconnect(First);

            CollectionAssert.AreEqual(new[] { (original, false), (original, true) }, joins);
            CollectionAssert.AreEqual(new[] { original }, leaves);
            Assert.IsFalse(_players.TryGetPlayer(First, out _));
            Assert.IsTrue(_players.TryGetConnection(original, out var current));
            Assert.AreEqual(Second, current);
            Assert.AreNotEqual(original, Login(First, "session-two"));
        }

        [Test]
        public void LoginCannotSwitchPlayersOnAnAlreadyRegisteredConnection()
        {
            Promote();
            var first = Login(First, "first");
            var second = Login(Second, "second");
            int authenticated = 0;
            int joins = 0;
            _auth.onConnection += (_, _) => ++authenticated;
            _players.onPlayerJoined += (_, _, _) => ++joins;
            foreach (var cookie in new[] { "unknown", "second" })
            {
                _auth.OnConnected(First, true);
                Receive(new AuthenticationRequest { cookie = cookie, version = NetworkManager.version ?? "v?" }, First);
                Assert.IsTrue(_players.TryGetConnection(first, out var a));
                Assert.IsTrue(_players.TryGetConnection(second, out var b));
                Assert.AreEqual(First, a);
                Assert.AreEqual(Second, b);
                Assert.AreEqual(0, joins);
            }
            Assert.AreEqual(2, authenticated);
        }

        [Test]
        public void PromotedLocalPlayerReclaimsItsSeatWithoutSharedPeerCookies()
        {
            Receive(new ServerLoginResponse(Local, new NetworkID(5, Local), "local-session"));
            Receive(new PlayerJoinedEvent(Local, First, null, null));
            Promote();
            Assert.IsTrue(_players.IsValidPlayer(Local));
            Assert.IsFalse(_players.IsPlayerConnected(Local));
            Assert.AreEqual("local-session", _players.promotedLocalCookie);
            Assert.AreEqual(Local, Login(Second, _players.promotedLocalCookie));
            Disconnect(First);
            Assert.IsTrue(_players.IsPlayerConnected(Local));
            Disconnect(Second);
            Assert.AreEqual(Local, Login(First, "local-session"));
        }

        [Test]
        public void TransferKeepsPendingPeerButDropsLocalAndExplicitlyDepartedCredentials()
        {
            Receive(new ServerLoginResponse(Local, new NetworkID(1, Local), "local-session"));
            JoinPeer(Local, First, "local-session");
            JoinPeer(Peer, Second, "returning-peer");
            JoinPeer(Other, new Connection(3), "departed-peer");
            _players.TransferToNewServer();
            Receive(new PlayerLeftEvent(Other));
            CollectionAssert.AreEqual(new[] { Peer }, _players.carriedPlayers);
            _players.TransferToNewServer();
            CollectionAssert.AreEqual(new[] { Peer }, _players.carriedPlayers);

            Promote();
            Assert.IsNull(_players.promotedLocalCookie);
            Assert.AreEqual(Peer, Login(First, "returning-peer"));
            Assert.AreEqual(new PlayerID(14, false), Login(Second, "departed-peer"));
            Assert.AreEqual(new PlayerID(15, false), Login(new Connection(3), "local-session"));
            Disconnect(First);
            Assert.AreEqual(Peer, Login(new Connection(4), "returning-peer"));
        }

        [Test]
        public void ForgettingAnOlderPeerDoesNotRemoveTheCurrentOwnerOfTheSameHash()
        {
            JoinPeer(Peer, First, "shared-fixture");
            JoinPeer(Other, Second, "shared-fixture");
            _players.TransferToNewServer();
            Receive(new PlayerLeftEvent(Peer));
            Promote();
            Assert.AreEqual(Other, Login(First, "shared-fixture"));
        }
    }
}
