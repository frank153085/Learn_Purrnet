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
    public sealed class DeltaSlotLifecycleTests
    {
        private const uint Key = 37;
        private GameObject _host;
        private BroadcastModule _broadcast;
        private AuthModule _auth;
        private PlayersManager _players;
        private PlayersBroadcaster _messages;
        private DeltaModule _delta;

        [OneTimeSetUp]
        public void RegisterPackers() => NetworkManager.CallAllRegisters();

        [SetUp]
        public void SetUp()
        {
            _host = new GameObject("Delta slot lifecycle");
            _host.SetActive(false);
            var transport = _host.AddComponent<LocalTransport>();
            var manager = _host.AddComponent<NetworkManager>();
            manager.transport = transport;
            _broadcast = new BroadcastModule(manager, true);
            _auth = new AuthModule(manager, _broadcast, new CookiesModule(CookieScope.LiveWithConnection, true));
            _players = new PlayersManager(manager, _auth, _broadcast);
            _messages = new PlayersBroadcaster(_broadcast, _players);
            _players.SetBroadcaster(_messages);
            _auth.SetPlayerModule(_players);
            _delta = new DeltaModule(_players, _messages);
            _players.Enable(true);
            _messages.Enable(true);
            _auth.Enable(true);
            _delta.Enable(true);
        }

        [TearDown]
        public void TearDown()
        {
            _delta.Disable(true);
            _auth.Disable(true);
            _messages.Disable(true);
            _players.Disable(true);
            _broadcast.Disable(true);
            Object.DestroyImmediate(_host);
        }

        // Use the server's normal connection lookup for every acknowledgement, including late arrivals.
        private void Receive<T>(int connection, T message)
        {
            using var data = BitPackerPool.Get();
            Packer<uint>.Write(data, Hasher.GetStableHashU32<T>());
            Packer<T>.Write(data, message);
            _broadcast.OnDataReceived(new Connection(connection), data.ToByteData(), true);
        }

        private PlayerID Join(int connection)
        {
            var conn = new Connection(connection);
            _auth.OnConnected(conn, true);
            Receive(connection, new AuthenticationRequest { version = NetworkManager.version, cookie = $"delta-{connection}" });
            Assert.IsTrue(_players.TryGetPlayer(conn, out var player));
            return player;
        }

        private void Ack<T>(int connection, uint id) =>
            Receive(connection, new DeltaAcknowledge
            {
                keyType = Hasher.GetStableHashU32<T>(), keyHash = Key, valueId = id
            });

        private bool Write(PlayerID player, int value)
        {
            using var data = BitPackerPool.Get();
            return _delta.Write<int>(data, player, Key, value);
        }

        [Test]
        public void ReusedSlotDropsOldBaselinesAndMissingFloorsAcrossTypes()
        {
            var departing = Join(1);
            var staying = Join(2);
            int slot = _delta.GetPlayerSlot(departing);
            int otherSlot = _delta.GetPlayerSlot(staying);
            Assert.AreNotEqual(slot, otherSlot);
            var signed = _delta.PrepareFanoutKey<int>(Key, 42);
            var unsigned = _delta.PrepareFanoutKey<uint>(Key, 42u);
            Ack<int>(2, 1);
            Ack<int>(1, 1);
            Assert.IsFalse(Write(departing, 42));
            Assert.AreEqual(0u, unsigned.GetAckedBaseline(slot));

            Ack<uint>(1, 1);
            Assert.AreEqual(1u, unsigned.GetAckedBaseline(slot));
            Receive(1, new DeltaBaselineMissing
            {
                keyType = Hasher.GetStableHashU32<uint>(), keyHash = Key, valueId = 1u
            });
            Ack<uint>(1, 1);
            Assert.AreEqual(0u, unsigned.GetAckedBaseline(slot));

            _players.OnDisconnected(new Connection(1), true);
            var replacement = Join(3);
            Assert.AreNotEqual(departing, replacement);
            Assert.AreEqual(slot, _delta.GetPlayerSlot(replacement));
            Assert.AreEqual(0u, signed.GetAckedBaseline(slot));
            Assert.AreEqual(1u, signed.GetAckedBaseline(otherSlot));

            Ack<int>(1, 1);
            Assert.IsTrue(Write(replacement, 42), "An old connection must not confirm the replacement's baseline.");
            Assert.IsFalse(Write(staying, 42));
            Ack<int>(3, 1);
            Ack<uint>(3, 1);
            Assert.IsFalse(Write(replacement, 42));
            Assert.AreEqual(1u, unsigned.GetAckedBaseline(slot));
        }

        [Test]
        public void LeavingInvalidatesTheMinimumAckAfterTheSlotArrayGrows()
        {
            // The initial acknowledgement array has 16 entries. Keep its first and last users live.
            for (int connection = 1; connection <= 17; connection++)
                Assert.AreEqual(connection - 1, _delta.GetPlayerSlot(Join(connection)));

            var state = _delta.PrepareFanoutKey<int>(Key, 1);
            for (int value = 2; value <= 64; value++)
                _delta.PrepareFanoutKey<int>(Key, value);
            Ack<int>(1, 1);
            Ack<int>(17, 48);
            Ack<int>(17, 7);
            Assert.AreEqual(48u, state.GetAckedBaseline(16));
            Assert.AreEqual(0u, state.Cleanup(float.PositiveInfinity));

            _players.OnDisconnected(new Connection(1), true);
            Assert.AreEqual(48u, state.Cleanup(float.PositiveInfinity));
            Assert.AreEqual(48u, state.GetAckedBaseline(16));
            var replacement = Join(18);
            Assert.AreEqual(0, _delta.GetPlayerSlot(replacement));
            Ack<int>(18, 7);
            Assert.AreEqual(0u, state.GetAckedBaseline(0), "The acknowledged entry has already been evicted.");
            Ack<int>(18, 48);
            Assert.AreEqual(48u, state.GetAckedBaseline(0));
        }

        [TestCase(false)]
        [TestCase(true)]
        public void RestartOrPromotionClearsSlotsAndRebuildsTheWireIndex(bool promote)
        {
            var first = Join(1);
            var second = Join(2);
            Assert.AreEqual(0, _delta.GetPlayerSlot(first));
            Assert.AreEqual(1, _delta.GetPlayerSlot(second));
            Assert.IsTrue(Write(second, 25));
            Ack<int>(2, 1);
            Assert.IsFalse(Write(second, 25));

            if (promote)
                _delta.PromoteToServerModule();
            else
            {
                _delta.Disable(true);
                _delta.Enable(true);
            }

            Assert.AreEqual(0, _delta.GetPlayerSlot(second));
            Assert.AreEqual(1, _delta.GetPlayerSlot(first));
            Assert.IsTrue(Write(first, 25));
            Assert.IsTrue(Write(second, 25));
            Ack<int>(2, 1);
            Assert.IsFalse(Write(second, 25));
            Assert.IsTrue(Write(first, 25));
        }
    }
}
