using System.Collections.Generic;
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

        // The reference encoder mirrors the pre-cursor wire format. Compare all payload bits,
        // including the partial last byte, and decode each new packet with a fresh baseline.
        [TestCase(21)]
        [TestCase(34)]
        [TestCase(57)]
        public void AckAndCleanupDeltasRestartAtTheSamePacketBoundaries(int mtu)
        {
            using var expected = BitPackerPool.Get();
            using var actual = BitPackerPool.Get();
            var output = new DeltaBatchCursor(actual);
            var entries = new List<(uint type, uint hash, uint value)>();
            PackedUInt prevType = default, prevHash = default, prevValue = default;
            int packets = 0;
            const uint count = 47;
            for (uint i = 1; i <= count; i++)
            {
                uint type = i <= 25 ? 0xA1234567u : uint.MaxValue;
                uint hash = i * 128 + 37;
                uint value = i % 3 == 0 ? 1u : uint.MaxValue - i;
                entries.Add((type, hash, value));

                DeltaPacker<PackedUInt>.Write(expected, prevType, type);
                DeltaPacker<PackedUInt>.Write(expected, prevHash, hash);
                DeltaPacker<PackedUInt>.Write(expected, prevValue, value);
                prevType = type;
                prevHash = hash;
                prevValue = value;
                bool full = expected.positionInBytes + 20 >= mtu;
                Assert.AreEqual(full, output.WriteAndCheckFull(type, hash, value, mtu));
                if (!full && i < count)
                    continue;

                Assert.AreEqual(expected.positionInBits, actual.positionInBits);
                Assert.IsTrue(new BitData(expected).Equals(new BitData(actual)), $"Packet {packets}");
                actual.ResetPositionAndMode(true);
                var input = new DeltaBatchCursor(actual);
                foreach (var entry in entries)
                {
                    var decoded = input.Read();
                    Assert.AreEqual(entry, (decoded.type.value, decoded.hash.value, decoded.value.value));
                }
                Assert.AreEqual(expected.positionInBits, actual.positionInBits);
                packets++;
                entries.Clear();
                expected.ResetPositionAndMode(false);
                prevType = prevHash = prevValue = default;
                output.ResetWriter();
                Assert.Zero(actual.positionInBits);
            }

            Assert.Greater(packets, 1);
        }

        [Test]
        public void EachAckPacketAppliesItsOwnDeltaBaselineToTheCorrectKeys()
        {
            int slot = _delta.GetPlayerSlot(Join(1));
            using var payload = BitPackerPool.Get();
            var output = new DeltaBatchCursor(payload);
            for (uint i = 0; i < 2; i++)
            {
                uint key = Key + i;
                var signed = _delta.PrepareFanoutKey<int>(key, 20);
                var unsigned = _delta.PrepareFanoutKey<uint>(key, 30u);
                output.WriteAndCheckFull(Hasher.GetStableHashU32<int>(), key, 1u, 1200);
                output.WriteAndCheckFull(Hasher.GetStableHashU32<uint>(), key, 1u, 1200);
                Receive(1, new DeltaBatch { data = new BitData(payload) });
                Assert.AreEqual(1u, signed.GetAckedBaseline(slot));
                Assert.AreEqual(1u, unsigned.GetAckedBaseline(slot));
                output.ResetWriter();
            }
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
