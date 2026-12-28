#if UNITY_EDITOR || PURR_RUNTIME_PROFILING
using System;
using System.Collections.Generic;
using NUnit.Framework;
using PurrNet.Modules;
using PurrNet.Packing;
using Stats = PurrNet.Profiler.Statistics;

namespace PurrNet.Tests
{
    public sealed partial class NetworkIdentityOwnershipTests
    {
        private SyncDictionary<int, int> BindDictionary(bool ownerAuth = false, bool ownerOnly = false,
            bool useForceSend = false)
        {
            BindHost();
            PackCollections.RegisterDictionary<int, int>();
            var dictionary = new SyncDictionary<int, int>(ownerAuth, useForceSend, ownerOnly);
            _root.RegisterModuleInternal("items", dictionary.GetType().Name, dictionary, true);
            Assert.IsTrue(_root.TryAddObserver(_manager.localPlayer));
            return dictionary;
        }

        // The server profiler records one entry per recipient, before transport dispatch.
        private List<string> CaptureDictionaryDispatch(Action act)
        {
            bool paused = Stats.paused;
            Stats.paused = false;
            Stats.inspecting++;
            try
            {
                Stats.MarkEndOfSampling();
                act();
                Stats.MarkEndOfSampling();
                var sent = new List<string>();
                foreach (var rpc in Stats.samples[Stats.samples.Count - 1].sentRpcs)
                {
                    if (rpc.context != _root) continue;
                    if (rpc.method == "HandleInitialStateTarget" || rpc.method == "SendInitialStateToAll")
                    {
                        using var reader = BitPackerPool.Get(rpc.data.ToByteData());
                        var snapshot = Packer<Dictionary<int, int>>.Read(reader);
                        Assert.AreEqual(1, snapshot.Count);
                        sent.Add($"{rpc.method} {snapshot[1]}");
                    }
                    else if (rpc.method == "SendSetToAll")
                    {
                        using var reader = BitPackerPool.Get(rpc.data.ToByteData());
                        Assert.AreEqual(1, Packer<int>.Read(reader));
                        sent.Add($"{rpc.method} {Packer<int>.Read(reader)}");
                    }
                    else sent.Add(rpc.method);
                }
                return sent;
            }
            finally
            {
                Stats.inspecting--;
                Stats.paused = paused;
                _manager.GetModule<RPCModule>(true).TransferToNewServer();
            }
        }

        [Test]
        public void DictionaryFlushesOnlyToObserversWhoseSnapshotHasCompleted()
        {
            var dictionary = BindDictionary();
            _root.TriggerOnObserverAdded(_manager.localPlayer, false);
            dictionary.sendIntervalInSeconds = float.MaxValue;
            var players = _manager.GetModule<PlayersManager>(true);
            var first = players.CreateBot();
            var second = players.CreateBot();
            try
            {
                dictionary[1] = 9;
                dictionary.Clear();
                dictionary[1] = 7;
                Assert.IsTrue(_root.TryAddObserver(first));
                Assert.IsTrue(_root.TryAddObserver(second));
                _root.TriggerOnPreObserverAdded(first, false);
                _root.TriggerOnPreObserverAdded(second, false);

                var sent = CaptureDictionaryDispatch(() =>
                {
                    _root.TriggerOnObserverAdded(first, false);
                    dictionary[1] = 8;
                    _root.TriggerOnObserverAdded(second, false);
                    dictionary.sendIntervalInSeconds = 0;
                    dictionary.OnTick();
                    dictionary.Remove(1);
                    dictionary.OnTick();
                });

                CollectionAssert.AreEqual(new[]
                {
                    "SendSetToAll 9", "SendClearToAll", "SendSetToAll 7", "HandleInitialStateTarget 7",
                    "SendSetToAll 8", "SendSetToAll 8", "HandleInitialStateTarget 8",
                    "SendRemoveToAll", "SendRemoveToAll", "SendRemoveToAll"
                }, sent);
            }
            finally
            {
                players.KickPlayer(first);
                players.KickPlayer(second);
            }
        }

        [Test]
        public void DictionaryDropsStaleChangesAndForcedResendAfterTemporaryLossOfControl()
        {
            var dictionary = BindDictionary(ownerAuth: true, useForceSend: true);
            _root.TriggerOnObserverAdded(_manager.localPlayer, false);
            var players = _manager.GetModule<PlayersManager>(true);
            var scenes = _manager.GetModule<ScenePlayersModule>(true);
            var ownership = new SceneOwnership(true);
            var bot = players.CreateBot();
            try
            {
                if (!scenes.IsPlayerLoadedInScene(bot, _scene))
                    scenes.AddPlayerToScene(bot, _scene);
                dictionary[1] = 7;
                Assert.IsTrue(ownership.GiveOwnership(_root, bot));
                _root.TriggerOnOwnerChanged(null, bot, asServer: true, isSpawner: false);
                Assert.IsFalse(dictionary.IsController(true));
                Assert.IsTrue(ownership.GiveOwnership(_root, _manager.localPlayer));
                _root.TriggerOnOwnerChanged(bot, _manager.localPlayer, asServer: true, isSpawner: false);
                Assert.IsTrue(dictionary.IsController(true));
                var sent = CaptureDictionaryDispatch(() =>
                {
                    dictionary.OnTick();
                    dictionary.OnTick();
                    dictionary[1] = 9;
                    dictionary.OnTick();
                    dictionary.OnTick();
                });
                CollectionAssert.AreEqual(new[] { "SendSetToAll 9", "SendInitialStateToAll 9" }, sent);
            }
            finally { players.KickPlayer(bot); }
        }

        [Test]
        public void OwnerOnlyDictionaryGivesNewOwnerASnapshotWithoutPreAdd()
        {
            var dictionary = BindDictionary(ownerOnly: true);
            dictionary[1] = 5;
            var local = _manager.localPlayer;
            _root.TriggerOnObserverAdded(local, false);
            Assert.IsTrue(new SceneOwnership(true).GiveOwnership(_root, local));
            var sent = CaptureDictionaryDispatch(() =>
            {
                _root.TriggerOnOwnerChanged(null, local, asServer: true, isSpawner: false);
                dictionary.OnTick();
                dictionary[1] = 6;
                dictionary.OnTick();
            });
            CollectionAssert.AreEqual(new[] { "HandleInitialStateTarget 5", "SendSetToAll 6" }, sent);
        }

        [Test]
        public void DictionarySendsOneSnapshotWhenOwnerIsAssignedInsideObserverCallback()
        {
            var dictionary = BindDictionary(ownerOnly: true);
            dictionary[1] = 7;
            _root.onAdding = player =>
            {
                Assert.IsTrue(new SceneOwnership(true).GiveOwnership(_root, player));
                _root.TriggerOnOwnerChanged(null, player, asServer: true, isSpawner: false);
            };
            var sent = CaptureDictionaryDispatch(() =>
            {
                _root.TriggerOnObserverAdded(_manager.localPlayer, false);
                dictionary[1] = 8;
                dictionary.OnTick();
            });
            CollectionAssert.AreEqual(new[] { "HandleInitialStateTarget 7", "SendSetToAll 8" }, sent);
        }

        [Test]
        public void AuthoritativeDictionarySpawnerSkipsCatchupAndReceivesLaterForcedState()
        {
            var dictionary = BindDictionary(ownerAuth: true, useForceSend: true);
            var local = _manager.localPlayer;
            Assert.IsTrue(new SceneOwnership(true).GiveOwnership(_root, local));
            _root.TriggerOnOwnerChanged(null, local, asServer: true, isSpawner: true);
            var sent = CaptureDictionaryDispatch(() =>
            {
                _root.TriggerOnPreObserverAdded(local, true);
                _root.TriggerOnObserverAdded(local, true);
                dictionary[1] = 7;
                dictionary.OnTick();
                dictionary.OnTick();
                dictionary.OnTick();
            });
            CollectionAssert.AreEqual(new[] { "SendSetToAll 7", "SendInitialStateToAll 7" }, sent);
        }
    }
}
#endif
