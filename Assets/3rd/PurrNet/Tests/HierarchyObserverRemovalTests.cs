using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using NUnit.Framework;
using PurrNet.Modules;
using PurrNet.Transports;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace PurrNet.Tests
{
    public sealed class HierarchyObserverRemovalTests
    {
        private static readonly PlayerID A = new(1, false);
        private static readonly PlayerID B = new(2, false);
        private NetworkManager _manager;
        private NetworkRules _rules;
        private NetworkPrefabs _prefabs;
        private HierarchyV2 _hierarchy;
        private NetworkIdentity _identity;
        private Scene _scene;
        private SceneID _id;
        private bool _runInBackground;
        private Action<PlayerID, NetworkIdentity, bool> _changed;
        private readonly List<string> _events = new();

        [UnitySetUp]
        public IEnumerator SetUp()
        {
            _events.Clear();
            _runInBackground = Application.runInBackground;
            ushort id = 60000;
            while (NetworkPoolManager.TryGetScenePool(new SceneID(id), out _))
                id--;
            _id = new SceneID(id);
            var host = new GameObject("Observer removal server");
            host.SetActive(false);
            var transport = host.AddComponent<LocalTransport>();
            _manager = host.AddComponent<NetworkManager>();
            _manager.startServerFlags = _manager.startClientFlags = StartFlags.None;
            _manager.transport = transport;
            _rules = ScriptableObject.CreateInstance<NetworkRules>();
            _prefabs = ScriptableObject.CreateInstance<NetworkPrefabs>();
            _prefabs.autoGenerate = false;
            _manager.SetNetworkRules(_rules);
            _manager.SetPrefabProvider(_prefabs);
            host.SetActive(true);
            _manager.StartServer();
            yield return null;
            Assert.IsTrue(_manager.isServer);

            _scene = SceneManager.CreateScene("Observer removal " + id);
            _hierarchy = new HierarchyV2(_manager, _id, _scene, _manager.scenePlayersModule,
                _manager.playerModule, true);
            var callback = typeof(HierarchyV2).GetMethod("OnObserverChanged",
                BindingFlags.Instance | BindingFlags.NonPublic);
            _changed = (Action<PlayerID, NetworkIdentity, bool>)callback.CreateDelegate(
                typeof(Action<PlayerID, NetworkIdentity, bool>), _hierarchy);

            var go = new GameObject("Observed identity");
            go.SetActive(false);
            SceneManager.MoveGameObjectToScene(go, _scene);
            _identity = go.AddComponent<NetworkIdentity>();
            _identity.SetIsSpawned(true, true);
            _identity.onObserverAdded += player => _events.Add($"added {player.id.value}");
            _hierarchy.onLateObserverAdded += (player, _) => _events.Add($"late {player.id.value}");
        }

        [UnityTearDown]
        public IEnumerator TearDown()
        {
            try
            {
                if (_identity)
                {
                    _identity.ClearObservers();
                    _identity.SetIsSpawned(false, true);
                    Object.DestroyImmediate(_identity.gameObject);
                }
                _hierarchy?.Cleanup();
                _hierarchy = null;
                if (_manager && _manager.isServer)
                    _manager.StopServer();
                yield return null;
            }
            finally
            {
                NetworkPoolManager.RemovePool(_id);
                if (_prefabs) NetworkPoolManager.RemovePool(_prefabs);
                if (_manager) Object.Destroy(_manager.gameObject);
                Object.Destroy(_rules);
                Object.Destroy(_prefabs);
                Application.runInBackground = _runInBackground;
            }
            if (_scene.IsValid() && _scene.isLoaded)
                yield return SceneManager.UnloadSceneAsync(_scene);
            yield return null;
        }

        private void QueueObserver(PlayerID player)
        {
            // Visibility updates membership before notifying the hierarchy.
            _identity.TryAddObserver(player);
            _changed(player, _identity, true);
        }

        [Test]
        public void ManualRemovalCancelsBeforeCallbacksAndUsesTheCurrentHierarchySubscription()
        {
            QueueObserver(A);
            QueueObserver(B);
            ObserverAction original = (_, _) => _events.Add("old subscription");
            _hierarchy.onObserverRemoved += original;
            _identity.onObserverRemoved += player =>
            {
                _events.Add($"identity {player.id.value} observing={_identity.IsObserver(player)}");
                _hierarchy.onObserverRemoved -= original;
                _hierarchy.onObserverRemoved += (removed, identity) =>
                    _events.Add($"hierarchy {removed.id.value} same={identity == _identity}");
                // A nested flush must already see the cancellation, but still dispatch B.
                _hierarchy.PostNetworkMessages();
            };

            _hierarchy.ManualRemoveObserver(_identity, A);
            _hierarchy.ManualRemoveObserver(_identity, A);
            _hierarchy.PostNetworkMessages();
            CollectionAssert.AreEqual(new[]
            {
                "identity 1 observing=False", "added 2", "late 2", "hierarchy 1 same=True"
            }, _events);
            CollectionAssert.AreEqual(new[] { B }, _identity.observers);
        }

        [Test]
        public void VisibilityRemovalKeepsTheNewAdditionQueuedDuringTheIdentityCallback()
        {
            QueueObserver(A);
            QueueObserver(B);
            _identity.onObserverRemoved += player =>
            {
                _events.Add($"identity {player.id.value}");
                QueueObserver(player);
            };
            _hierarchy.onObserverRemoved += (player, _) => _events.Add($"hierarchy {player.id.value}");
            Assert.IsTrue(_identity.TryRemoveObserver(A));
            _changed(A, _identity, false);
            _hierarchy.PostNetworkMessages();
            _hierarchy.PostNetworkMessages();

            CollectionAssert.AreEqual(new[]
            {
                "identity 1", "hierarchy 1", "added 2", "added 1", "late 2", "late 1"
            }, _events);
            CollectionAssert.AreEqual(new[] { B, A }, _identity.observers);
        }
    }
}
