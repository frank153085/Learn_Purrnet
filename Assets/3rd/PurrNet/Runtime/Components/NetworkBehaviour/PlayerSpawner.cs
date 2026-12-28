using System.Collections.Generic;
using PurrNet.Logging;
using PurrNet.Modules;
using PurrNet.Pooling;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace PurrNet
{
    public struct SpawnPoint
    {
        public Vector3 position;
        public Quaternion rotation;
    }

    public interface IProvideSpawnPoints
    {
        public SpawnPoint NextSpawnPoint(PlayerID player, SceneID scene);
    }

    public interface IProvidePrefabInstantiated
    {
        public void OnPrefabInstantiated(GameObject prefabInstance, PlayerID player, SceneID scene);
    }

    [AddComponentMenu("PurrNet/Player Spawner")]
    public class PlayerSpawner : PurrMonoBehaviour
    {
        [SerializeField] private GameObject _playerPrefab;
        [Tooltip("Even if rules are to not despawn on disconnect, this will ignore that and always spawn a player.")]
        [SerializeField] private bool _ignoreNetworkRules;

        [SerializeField] private List<Transform> spawnPoints = new List<Transform>();
        public IReadOnlyList<Transform> SpawnPoints => spawnPoints;
        private int _currentSpawnPoint;

        private IProvideSpawnPoints _spawnPointProvider;
        private IProvidePrefabInstantiated _prefabInstantiatedProvider;
        private NetworkManager _server;
        private ScenePlayersModule _scenePlayers;
        private readonly HashSet<PlayerID> _spawning = new();

        /// <summary>
        /// Sets a provider that will be used to provide spawn points for players.
        /// Spawn points lists will be ignored.
        /// </summary>
        public void SetRespawnPointProvider(IProvideSpawnPoints provider)
        {
            _spawnPointProvider = provider;
        }

        /// <summary>
        /// Resets the spawn point provider.
        /// Uses the spawn points list instead.
        /// </summary>
        public void ResetSpawnPointProvider()
        {
            _spawnPointProvider = null;
        }

        /// <summary>
        /// Sets a provider that will be used to notify when a player prefab has been instantiated.
        /// </summary>
        public void SetPrefabInstantiatedProvider(IProvidePrefabInstantiated provider)
        {
            _prefabInstantiatedProvider = provider;
        }

        /// <summary>
        /// Resets the prefab instantiated provider.
        /// </summary>
        public void ResetPrefabInstantiatedProvider()
        {
            _prefabInstantiatedProvider = null;
        }

        private void Awake()
        {
            CleanupSpawnPoints();
        }

        private void CleanupSpawnPoints()
        {
            bool hadNullEntry = false;
            for (int i = 0; i < spawnPoints.Count; i++)
            {
                if (!spawnPoints[i])
                {
                    hadNullEntry = true;
                    spawnPoints.RemoveAt(i);
                    i--;
                }
            }

            if (hadNullEntry)
            {
                _currentSpawnPoint = 0;
                PurrLogger.LogWarning($"Some spawn points were invalid and have been cleaned up.", this);
            }
        }

        public override void Subscribe(NetworkManager manager, bool asServer)
        {
            if (!asServer || !manager.TryGetModule(out ScenePlayersModule scenePlayers, true) ||
                _scenePlayers == scenePlayers)
                return;

            Detach();
            _server = manager;
            _scenePlayers = scenePlayers;
            scenePlayers.onPlayerLoadedScene += OnPlayerLoadedScene;

            if (!manager.TryGetModule(out ScenesModule scenes, true) ||
                !scenes.TryGetSceneID(gameObject.scene, out var scene) ||
                !scenePlayers.TryGetPlayersInScene(scene, out var players) || players.Count == 0)
                return;

            // A spawn provider can remove players or disable this spawner synchronously.
            using var snapshot = DisposableList<PlayerID>.Create(players.Count);
            snapshot.AddRange(players);
            foreach (var player in snapshot)
            {
                if (_scenePlayers != scenePlayers)
                    break;
                OnPlayerLoadedScene(player, scene, true);
            }
        }

        public override void Unsubscribe(NetworkManager manager, bool asServer)
        {
            if (asServer && manager == _server)
                Detach();
        }

        private void OnDestroy() => Detach();

        private void Detach()
        {
            if (_scenePlayers != null)
                _scenePlayers.onPlayerLoadedScene -= OnPlayerLoadedScene;
            _scenePlayers = null;
            _server = null;
        }

        private void OnPlayerLoadedScene(PlayerID player, SceneID scene, bool asServer)
        {
            if (!asServer || !_server || !_server.TryGetModule(out ScenesModule scenes, true))
                return;

            var unityScene = gameObject.scene;

            if (!scenes.TryGetSceneID(unityScene, out var sceneID) || sceneID != scene ||
                !_scenePlayers.IsPlayerLoadedInScene(player, scene) || !_spawning.Add(player))
                return;

            try
            {
                SpawnForPlayer(_server, player, scene, unityScene);
            }
            finally
            {
                _spawning.Remove(player);
            }
        }

        private void SpawnForPlayer(NetworkManager main, PlayerID player, SceneID scene, Scene unityScene)
        {
            // Even with despawn-on-disconnect, re-enabling a spawner can replay a live avatar.
            if (!_ignoreNetworkRules && PlayerOwnsPlayerPrefab(main, player, unityScene))
                return;

            GameObject newPlayer;
            NetworkIdentity identity;

            CleanupSpawnPoints();

            if (_spawnPointProvider != null)
            {
                var point = _spawnPointProvider.NextSpawnPoint(player, scene);
                if (_server != main || !_scenePlayers.IsPlayerLoadedInScene(player, scene))
                    return;
                newPlayer = SpawnPlayer(point.position, point.rotation, unityScene, out identity);
            }
            else if (spawnPoints.Count > 0)
            {
                var spawnPoint = spawnPoints[_currentSpawnPoint];
                _currentSpawnPoint = (_currentSpawnPoint + 1) % spawnPoints.Count;
                newPlayer = SpawnPlayer(spawnPoint.position, spawnPoint.rotation, unityScene, out identity);
            }
            else
            {
                _playerPrefab.transform.GetPositionAndRotation(out var position, out var rotation);
                newPlayer = SpawnPlayer(position, rotation, unityScene, out identity);
            }

            if (!newPlayer)
                return;

            _prefabInstantiatedProvider?.OnPrefabInstantiated(newPlayer, player, scene);

            if (identity)
                identity.GiveOwnership(player);
        }

        private bool PlayerOwnsPlayerPrefab(NetworkManager main, PlayerID player, Scene scene)
        {
            if (!main.TryGetModule(out GlobalOwnershipModule ownership, true))
                return false;

            if (main.prefabProvider == null || !main.prefabProvider.TryGetPrefabData(_playerPrefab, out var prefabData))
                return false;

            bool acrossScenes = !main.networkRules.ShouldDespawnOnOwnerDisconnect() || main.isPromotedHost;
            foreach (var owned in ownership.EnumerateAllPlayerOwnedIds(player))
            {
                if (owned && owned.scopedPrefabId == prefabData.prefabId &&
                    (acrossScenes || owned.gameObject.scene == scene))
                    return true;
            }

            return false;
        }

        private GameObject SpawnPlayer(Vector3 position, Quaternion rotation, Scene unityScene,
            out NetworkIdentity identity)
        {
            identity = null;

            var newPlayer = UnityProxy.Instantiate(_playerPrefab, position, rotation, unityScene);

            if (!newPlayer)
                return null;

            if (!newPlayer.TryGetComponent(out identity))
                return newPlayer;

            var nm = _server;

            if (nm && !identity.IsSpawned(nm.isServer))
                nm.Spawn(newPlayer);

            return newPlayer;
        }
    }
}
