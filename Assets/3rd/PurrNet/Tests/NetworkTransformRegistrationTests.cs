using NUnit.Framework;
using PurrNet.Modules;
using UnityEngine;

namespace PurrNet.Tests
{
    public sealed class NetworkTransformRegistrationTests
    {
        private NetworkTransform _nt;
        private NetworkTransformModule _client;

        [SetUp]
        public void SetUp()
        {
            var go = new GameObject("Registration");
            go.SetActive(false);
            _nt = go.AddComponent<NetworkTransform>();
            _client = new NetworkTransformModule(null, null, null, default, null);
        }

        [TearDown]
        public void TearDown() => Object.DestroyImmediate(_nt.gameObject);

        [Test]
        public void RegistrationNeedsAnIdAndOnlyBeginsOncePerSide()
        {
            _client.Register(_nt);
            Assert.IsFalse(_nt.registration.registered);
            Assert.AreEqual(-1, _nt.registration.GetIndex(false));
            Assert.AreEqual(-1, _nt.registration.GetIndex(true));

            _nt.SetID(new NetworkID(12));
            _client.Register(_nt);
            _client.Register(_nt);
            Assert.AreSame(_client, _nt.registration.client);
            Assert.AreEqual(0, _nt.registration.GetIndex(false));
            Assert.AreEqual(1u, _nt.registration.life);
        }

        [TestCase(true)]
        [TestCase(false)]
        public void AHostRetainsItsIdUntilBothSidesLeave(bool serverFirst)
        {
            var server = new NetworkTransformModule(null, null, null, default, null);
            server.PromoteToServerModule();
            var id = new NetworkID(17);
            _nt.SetID(id);
            server.Register(_nt);
            _client.Register(_nt);
            Assert.AreEqual(2u, _nt.registration.life);

            var first = serverFirst ? server : _client;
            var second = serverFirst ? _client : server;
            first.Unregister(_nt);
            first.Unregister(_nt);
            Assert.IsTrue(_nt.registration.registered);
            Assert.AreEqual(id, _nt.registration.id);
            Assert.AreEqual(-1, _nt.registration.GetIndex(serverFirst));
            Assert.AreEqual(0, _nt.registration.GetIndex(!serverFirst));
            Assert.AreSame(second, serverFirst ? _nt.registration.client : _nt.registration.server);

            second.Unregister(_nt);
            Assert.IsFalse(_nt.registration.registered);
            Assert.AreEqual(default(NetworkID), _nt.registration.id);
            Assert.IsNull(_nt.registration.client);
            Assert.IsNull(_nt.registration.server);
            Assert.AreEqual(2u, _nt.registration.life);
        }

        [Test]
        public void PromotingAModuleTransfersTheExistingSlotAndLifetime()
        {
            _nt.SetID(new NetworkID(15));
            _client.Register(_nt);
            _client.PromoteToServerModule();
            Assert.AreSame(_client, _nt.registration.server);
            Assert.IsNull(_nt.registration.client);
            Assert.AreEqual(-1, _nt.registration.GetIndex(false));
            Assert.AreEqual(0, _nt.registration.GetIndex(true));
            Assert.AreEqual(1u, _nt.registration.life);
            _client.Unregister(_nt);
            Assert.IsFalse(_nt.registration.registered);
        }

        [Test]
        public void LateAcksCannotSeedTheNextOccupantOfAReusedSlot()
        {
            _nt.SetID(new NetworkID(26));
            _client.Register(_nt);
            var stream = new NTUnreliableSendStream();
            stream.slots.EnsureCapacity(1);
            QueuePacket(stream, 1);
            _client.Unregister(_nt);
            _client.Register(_nt);
            QueuePacket(stream, 2);

            _client.ProcessAck(stream, 1, 0);
            Assert.IsFalse(stream.slots.baselines[0].has);
            _client.ProcessAck(stream, 2, 0);
            Assert.IsTrue(stream.slots.baselines[0].has);
            Assert.AreEqual(2, stream.slots.baselines[0].tick);
        }

        private void QueuePacket(NTUnreliableSendStream stream, ushort seq)
        {
            var entries = NTSharedEntries.Rent();
            NTSharedEntries.Retain(entries);
            entries.hasAbsolute = true;
            entries.Add(new NTUnreliableEntry
            {
                transform = _nt, nid = _nt.registration.id, life = _nt.registration.life, tick = seq
            });
            stream.delivery.ring[seq] = new NTUnreliableSlot { used = true, seq = seq, entries = entries };
        }
    }
}
