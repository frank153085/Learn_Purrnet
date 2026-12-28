using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using NUnit.Framework;
using PurrNet.Modules;
using PurrNet.Packing;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace PurrNet.Tests
{
    public sealed class SyncStateLifetimeTests
    {
        [OneTimeSetUp]
        public void Register() => NetworkManager.CallAllRegisters();

        private static void Predict(ValidatedSyncVar<int> value, uint id, int display)
        {
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
            var type = value.GetType();
            type.GetField("_display", flags).SetValue(value, display);
            type.GetField("_pendingId", flags).SetValue(value, id);
            type.GetField("_hasPending", flags).SetValue(value, true);
        }

        [Test]
        public void RejectRestoresAuthorityAndConsumesExactlyOneReply()
        {
            var value = new ValidatedSyncVar<int>(3);
            var replies = new List<(int, int)>();
            value.onValidationFail += (failed, current) => replies.Add((failed, current));
            Predict(value, 5, 11);
            value.ResolveOwner(4, false, 1, 8);
            value.ResolveOwner(6, true, 2, 9);
            Assert.AreEqual(11, value.value);
            value.ResolveOwner(5, false, 7, 11);
            value.ResolveOwner(5, true, 11, 7);
            Assert.AreEqual(7, value.value);
            CollectionAssert.AreEqual(new[] { (11, 7) }, replies);
            value.OnPoolReset();
            Assert.AreEqual(3, value.value);
        }

        [Test]
        public void OwnerChangeRetiresPredictionsBeforeLateAcknowledgement()
        {
            var value = new ValidatedSyncVar<int>(4);
            Predict(value, 10, 27);
            value.OnOwnerChanged(new PlayerID(1, false), new PlayerID(2, false), false, false);
            value.ResolveOwner(10, true, 27, 4);
            Assert.AreEqual(4, value.value);
            Predict(value, 11, 32);
            value.ResolveOwner(10, false, 4, 27);
            Assert.AreEqual(32, value.value);
            value.ResolveOwner(11, true, 32, 4);
            Assert.IsFalse(value.IsPending(11));
        }

        [Test]
        public void InputResendsOnlyLatestUntilMatchingAck()
        {
            var input = new SyncInput<int>(3);
            input.SetDirty();
            Assert.IsTrue(input.TryGetInput(out var first, out var fresh) && fresh);
            Assert.IsTrue(input.TryGetInput(out var repeat, out fresh) && !fresh);
            Assert.AreEqual(first, repeat);
            input.SetDirty();
            Assert.IsTrue(input.TryGetInput(out var second, out fresh) && fresh);
            input.ConfirmInput(first);
            input.ConfirmInput(second + 1);
            Assert.IsTrue(input.TryGetInput(out repeat, out fresh));
            Assert.AreEqual(second, repeat);
            input.ConfirmInput(second);
            Assert.IsFalse(input.TryGetInput(out _, out _));
        }

        [Test]
        public void InputIgnoresDuplicatesAndLateSamplesAndRestartsAfterDespawn()
        {
            var input = new SyncInput<int>(3);
            var events = new List<int>();
            input.onChanged += events.Add;
            input.ReceiveInput(9, 2);
            input.ReceiveInput(5, 1);
            input.ReceiveInput(9, 2);
            Assert.AreEqual(9, input.value);
            input.OnDespawned();
            Assert.AreEqual(3, input.value);
            input.ReceiveInput(6, 1);
            CollectionAssert.AreEqual(new[] { 9, 6 }, events);
        }

        private sealed class StreamKey : IStableHashable
        {
            public uint GetStableHash() => 81234u;
        }

        [Test]
        public void DeltaRetriesLostChunkRejectsReorderingAndReplaysForNewObserver()
        {
            var source = new DeltaModule(null, null);
            var sink = new DeltaModule(null, null);
            var player = new PlayerID(46, false);
            var other = new PlayerID(47, false);
            var sender = new ReliableDeltaStream<int>(new StreamKey());
            var receiver = new ReliableDeltaStream<int>(new StreamKey());
            try
            {
                sender[1] = 23;
                sender.OnObserverAdded(player);
                using var lost = BitPackerPool.Get();
                using var repeat = BitPackerPool.Get();
                using var next = BitPackerPool.Get();
                Assert.IsTrue(sender.WriteChunk(source, player, lost));
                Assert.IsTrue(sender.WriteChunk(source, player, repeat));
                sender[1] = 39;
                Assert.IsTrue(sender.WriteChunk(source, player, next));
                next.ResetPositionAndMode(true);
                receiver.ReadChunk(sink, next);
                repeat.ResetPositionAndMode(true);
                receiver.ReadChunk(sink, repeat);
                Assert.AreEqual(39, receiver[1]);
                source.ConfirmDeliveryForTests<int>(player, sender.KeyHash(1), 2);
                using var final = BitPackerPool.Get();
                Assert.IsFalse(sender.WriteChunk(source, player, final));
                Assert.AreEqual(0, final.positionInBits);
                sender.OnObserverAdded(other);
                using var late = BitPackerPool.Get();
                Assert.IsTrue(sender.WriteChunk(source, other, late));
                sink.PromoteToServerModule();
                receiver.OnPoolReset();
                Assert.AreEqual(0, receiver[1]);
                late.ResetPositionAndMode(true);
                receiver.ReadChunk(sink, late);
                Assert.AreEqual(39, receiver[1]);
                sender.OnObserverRemoved(other);
                Assert.IsFalse(sender.WriteChunk(source, other, final));
            }
            finally
            {
                source.PromoteToServerModule();
                sink.PromoteToServerModule();
            }
        }

        [Test]
        public void DeltaFiltersAcknowledgedEntriesButKeepsAnExplicitResetToBaseline()
        {
            var source = new DeltaModule(null, null);
            var sink = new DeltaModule(null, null);
            var player = new PlayerID(51, false);
            var bot = new PlayerID(52, true);
            var sender = new ReliableDeltaStream<int>(new StreamKey());
            var receiver = new ReliableDeltaStream<int>(new StreamKey());
            void Deliver()
            {
                using var data = BitPackerPool.Get();
                Assert.IsTrue(sender.WriteChunk(source, player, data));
                int written = data.positionInBits;
                data.ResetPositionAndMode(true);
                receiver.ReadChunk(sink, data);
                Assert.AreEqual(written, data.positionInBits);
            }

            try
            {
                sender[1] = 23;
                sender.OnObserverAdded(bot);
                using var unused = BitPackerPool.Get();
                Assert.IsFalse(sender.WriteChunk(source, bot, unused));
                sender.OnObserverAdded(player);
                Deliver();
                source.ConfirmDeliveryForTests<int>(player, sender.KeyHash(1), 1);
                sender[2] = 86;
                Deliver();
                Assert.AreEqual(86, receiver[2]);
                sender[1] = 39;
                Deliver();
                Assert.AreEqual(39, receiver[1]);
                sender[1] = 23;
                Deliver();
                Assert.AreEqual(23, receiver[1]);
                source.ConfirmDeliveryForTests<int>(player, sender.KeyHash(2), 1);
                Assert.IsFalse(sender.WriteChunk(source, player, unused));
            }
            finally
            {
                source.PromoteToServerModule();
                sink.PromoteToServerModule();
            }
        }

        [Test]
        public void NestedEventDoesNotReturnOuterPackerOrLeakAfterException()
        {
            var signal = new SyncEvent<int, int>();
            var packet = new SyncEventPayload().AddData(1).AddData(4);
            var outer = packet.Borrow().data.packer;
            var values = new List<int>();
            signal.AddListener((a, b) =>
            {
                values.Add(a + b);
                if (a == 1) signal.Invoke(2, 7);
                else
                {
                    using var rented = BitPackerPool.Get();
                    Assert.AreNotSame(outer, rented);
                }
            });
            signal.AddListener((a, b) => values.Add(b));
            signal.InvokePacket(packet);
            CollectionAssert.AreEqual(new[] { 5, 9, 7, 4 }, values);
            using var current = BitPackerPool.Get();
            Assert.AreSame(outer, current);
            Assert.Throws<ObjectDisposedException>(() => packet.Borrow());
            packet.Dispose();
            using var spare = BitPackerPool.Get();
            Assert.AreNotSame(current, spare);

            var failing = new SyncEvent<int>();
            failing.AddListener(_ => throw new InvalidOperationException("listener"));
            var second = new SyncEventPayload().AddData(3);
            var secondPacker = second.Borrow().data.packer;
            Assert.Throws<InvalidOperationException>(() => failing.InvokePacket(second));
            using var recovered = BitPackerPool.Get();
            Assert.AreSame(secondPacker, recovered);
        }

        [Test]
        public void LateTimerRestoresPauseAndReconcilesWithoutReplayingStart()
        {
            var timer = new SyncTimer(manualUpdate: true);
            int starts = 0, resumes = 0, ticks = 0;
            timer.onTimerStart += () => starts++;
            timer.onTimerResumed += () => resumes++;
            timer.onTimerSecondTick += () => ticks++;
            timer.RestoreTimer(4, TimerState.Paused);
            timer.Advance(1);
            Assert.AreEqual(4, timer.remaining);
            timer.ProcessTimerEvent(TimerEvent.Resume, 0, false);
            timer.ProcessTimerEvent(TimerEvent.Resume, 0, false);
            timer.OnTick(3);
            Assert.AreEqual(4, timer.remaining);
            timer.ProcessTimerEvent(TimerEvent.Start, 2, true);
            timer.Advance(1);
            Assert.AreEqual(1, timer.remaining);
            timer.OnPoolReset();
            Assert.AreEqual(0, timer.remaining);
            Assert.IsFalse(timer.isRunning || timer.isPaused);
            timer.ProcessTimerEvent(TimerEvent.Start, 2, false);
            timer.Advance(3);
            Assert.AreEqual(0, timer.remaining);
            Assert.AreEqual((0, 1, 1), (starts, resumes, ticks));
        }
    }

    public sealed partial class NetworkIdentityOwnershipTests
    {
        [UnityTest]
        public IEnumerator SyncStateLifetimeHostCanReturnToInitialInputBeforeDelayExpires()
        {
            BindHost();
            var input = new SyncInput<int>(3, 60000);
            _root.RegisterModuleInternal("input", nameof(SyncInput<int>), input, true);
            var values = new List<int>();
            input.onChanged += values.Add;
            input.value = 9;
            input.OnTick(0);
            input.value = 3;
            input.OnTick(0);
            Assert.AreEqual(3, input.value);
            input.simulatedHostPing = 0;
            input.OnTick(0);
            CollectionAssert.AreEqual(new[] { 9, 3 }, values);
            input.value = 7;
            input.OnPoolReset();
            input.OnTick(0);
            Assert.AreEqual(3, input.value);
            yield break;
        }

        [UnityTest]
        public IEnumerator SyncStateLifetimeLazyReferenceResolvesReplacementAndDropsOldSubscriptions()
        {
            BindHost();
            var link = new SyncLazyRef<NetworkIdentity>();
            _root.RegisterModuleInternal("lazy", nameof(SyncLazyRef<NetworkIdentity>), link, true);
            var idField = link.GetType().GetField("_networkID", BindingFlags.NonPublic | BindingFlags.Instance);
            var id = (SyncVar<GlobalNetworkID>)idField.GetValue(link);
            var first = CreateProbe("first lazy target");
            var second = CreateProbe("next lazy target");
            var changes = new List<NetworkIdentity>();
            link.onChanged += (_, next) => changes.Add(next);
            try
            {
                id.value = new GlobalNetworkID(_scene, new NetworkID(7811));
                link.OnEarlySpawn(true);
                _server.ManualEarlySpawn(first, new NetworkID(7811));
                _server.ManualFinalizeSpawn(first);
                Assert.AreSame(first, link.value);
                id.value = new GlobalNetworkID(_scene, new NetworkID(7812));
                Assert.IsNull(link.value);
                _server.ManualEarlySpawn(second, new NetworkID(7812));
                _server.ManualFinalizeSpawn(second);
                Assert.AreSame(second, link.value);
                _server.ManualDespawn(second);
                Assert.IsNull(link.value);
                link.OnDespawned();
                id.value = new GlobalNetworkID(_scene, new NetworkID(7811));
                Assert.IsNull(link.value);
                CollectionAssert.AreEqual(new NetworkIdentity[] { first, null, second, null }, changes);
                id.OnPoolReset();
                link.OnPoolReset();
                link.OnEarlySpawn(true);
                id.value = new GlobalNetworkID(_scene, new NetworkID(7811));
                Assert.AreSame(first, link.value);
            }
            finally
            {
                link.OnDespawned();
                if (first.isSpawned) _server.ManualDespawn(first);
                if (second.isSpawned) _server.ManualDespawn(second);
                Object.DestroyImmediate(first.gameObject);
                Object.DestroyImmediate(second.gameObject);
            }
            yield break;
        }
    }
}
