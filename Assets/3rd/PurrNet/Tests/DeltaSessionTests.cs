using System.Collections.Generic;
using System.Reflection;
using NUnit.Framework;
using PurrNet.Modules;
using PurrNet.Packing;
using PurrNet.Transports;
using PurrNet.Utils;
using UnityEngine;
using Object = UnityEngine.Object;

namespace PurrNet.Tests
{
    public sealed class DeltaSessionTests
    {
        private const uint Key = 37;
        private readonly PlayerID _first = new PlayerID(1, false);
        private readonly PlayerID _second = new PlayerID(2, false);
        private DeltaModule _source;
        private DeltaModule _receiver;

        [OneTimeSetUp]
        public void Register() => NetworkManager.CallAllRegisters();

        [SetUp]
        public void SetUp()
        {
            _source = new DeltaModule(null, null);
            _receiver = new DeltaModule(null, null);
            _receiver.PromoteToServerModule();
        }

        [TearDown]
        public void TearDown()
        {
            _source.PromoteToServerModule();
            _receiver.PromoteToServerModule();
        }

        private int Deliver(PlayerID from, int value)
        {
            using var data = BitPackerPool.Get();
            _source.Write<int>(data, from, Key, value);
            data.ResetPositionAndMode(true);
            int received = default;
            _receiver.Read<int>(data, Key, from, ref received);
            return received;
        }

        [Test]
        public void FutureAckDoesNotSilentlyBecomeValidWhenTheHeadAdvances()
        {
            int slot = _source.GetPlayerSlot(_first);
            var state = _source.PrepareFanoutKey<int>(Key, 10);
            state.ValidateAck(slot, 2);
            _source.PrepareFanoutKey<int>(Key, 11);
            Assert.AreEqual(0u, state.GetAckedBaseline(slot));
            state.ValidateAck(slot, 1);
            state.ResetAck(slot, 9);
            Assert.AreEqual(1u, state.GetAckedBaseline(slot));
        }

        [Test]
        public void FirstMissingBeforeAnyAckForcesANewIdAndIgnoresTheLateAck()
        {
            int slot = _source.GetPlayerSlot(_first);
            var state = _source.PrepareFanoutKey<int>(Key, 12);
            state.ResetAck(slot, 1);
            state.ValidateAck(slot, 1);
            Assert.AreEqual(0u, state.GetAckedBaseline(slot));
            Assert.AreEqual(12, Deliver(_first, 12));
            state.ValidateAck(slot, 2);
            Assert.AreEqual(2u, state.GetAckedBaseline(slot));
            Assert.AreEqual(13, Deliver(_first, 13));
        }

        [Test]
        public void RepeatingAValueIdFromAnotherSenderDoesNotOverwriteTheBaseline()
        {
            Assert.AreEqual(100, Deliver(_first, 100));
            int slot = _source.GetPlayerSlot(_first);
            _source.PrepareFanoutKey<int>(Key, 100).ValidateAck(slot, 1);
            var original = _source;
            _source = new DeltaModule(null, null);
            try
            {
                Assert.AreEqual(500, Deliver(_second, 500));
            }
            finally
            {
                _source.PromoteToServerModule();
                _source = original;
            }
            Assert.AreEqual(100, Deliver(_first, 100));
        }

        [Test]
        public void PromotionReleasesPendingAcksAndInvalidatesInFlightValidation()
        {
            Deliver(_first, 100);
            var field = typeof(DeltaModule).GetField("_acknowledgements", BindingFlags.Instance | BindingFlags.NonPublic);
            var queue = (List<DeltaAcknowledgeBatch>)field.GetValue(_receiver);
            var entries = queue[0].entries;
            Assert.IsFalse(entries.isDisposed);
            _receiver.PromoteToServerModule();
            Assert.IsTrue(entries.isDisposed);
            Assert.IsEmpty(queue);
            Assert.IsFalse(DeltaModule.RejectLastRead<int>());
        }

        [Test]
        public void IndependentSessionsCanRejectTheSameValueId()
        {
            for (int i = 0; i < 2; i++)
            {
                _source.PromoteToServerModule();
                _receiver.PromoteToServerModule();
                Deliver(_first, 100);
                Assert.IsTrue(DeltaModule.RejectLastRead<int>());
                Assert.IsFalse(DeltaModule.RejectLastRead<int>());
            }
            CollectionAssert.AreEqual(new uint[] { 1, 1 }, _receiver.sentBaselineMissingForTests);
        }

        [Test]
        public void DeferredDisconnectRetiresOnlyThatConnectionsRemainingMessages()
        {
            var host = new GameObject("deferred broadcast");
            host.SetActive(false);
            var transport = host.AddComponent<LocalTransport>();
            var manager = host.AddComponent<NetworkManager>();
            manager.transport = transport;
            var bus = new BroadcastModule(manager, true);
            var calls = new List<int>();
            var first = new Connection(1);
            var second = new Connection(2);
            void Queue(Connection conn, int value)
            {
                using var data = BitPackerPool.Get();
                Packer<uint>.Write(data, Hasher.GetStableHashU32<int>());
                Packer<int>.Write(data, value);
                bus.OnDataReceived(conn, data.ToByteData(), true);
            }

            try
            {
                bus.Subscribe<int>((conn, value, _) =>
                {
                    calls.Add(value);
                    if (value == 1)
                        bus.OnDisconnected(conn, true);
                });
                bus.SetDeferNonImmediate(true);
                Queue(second, 9);
                Queue(first, 1);
                Queue(first, 2);
                bus.DrainDeferred(first);
                bus.OnConnected(first, true);
                Queue(first, 3);
                bus.DrainDeferred();
                CollectionAssert.AreEqual(new[] { 1, 9, 3 }, calls);
            }
            finally
            {
                bus.Disable(true);
                Object.DestroyImmediate(host);
            }
        }

        [Test]
        public void CacheSnapshotsSurviveInputDisposalEvictionAndIndependentReads()
        {
            using var cache = new DeltaCache();
            using var confirmed = new DeltaIDs();
            for (int i = 0; i <= 32; i++)
            {
                using var input = new DeltaMessage
                {
                    key = DeltaValue.FromValue(123),
                    value = DeltaValue.FromValue(2000 + i),
                    messageId = i
                };
                Assert.AreEqual(i, cache.GetNextMessageId(input.key));
                cache.Cache(input);
                confirmed.Comfirm(input.key, i);
            }

            using var key = DeltaValue.FromValue(123);
            confirmed.Comfirm(key, 0);
            Assert.IsTrue(confirmed.TryGetLatest(key, out int last));
            Assert.AreEqual(32, last);
            Assert.IsFalse(cache.TryGetDeltaMessage(key, 0, out _));
            for (int i = 0; i < 2; i++)
            {
                Assert.IsTrue(cache.TryGetDeltaMessage(key, 1, out var message));
                using (message)
                {
                    Assert.AreEqual(2001, message.value.Deserialize<int>());
                    Assert.IsTrue(message.value.container.isWriting);
                }
            }
        }
    }
}
