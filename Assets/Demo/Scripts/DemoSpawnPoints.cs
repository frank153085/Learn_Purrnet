using PurrNet;
using PurrNet.Modules;
using UnityEngine;

namespace LearnPurrnet
{
    [RequireComponent(typeof(PlayerSpawner))]
    public sealed class DemoSpawnPoints : MonoBehaviour, IProvideSpawnPoints
    {
        private PlayerSpawner spawner;

        private void Awake()
        {
            spawner = GetComponent<PlayerSpawner>();
            spawner.SetRespawnPointProvider(this);
        }

        public SpawnPoint NextSpawnPoint(PlayerID player, SceneID scene)
        {
            // 房间最多两人。重连时从离场上玩家更远的一侧加入。
            var currentPlayer = FindFirstObjectByType<DemoPlayer>();
            var spawn = spawner.SpawnPoints[0];
            if (currentPlayer)
            {
                var position = currentPlayer.transform.position;
                foreach (var candidate in spawner.SpawnPoints)
                {
                    if ((candidate.position - position).sqrMagnitude > (spawn.position - position).sqrMagnitude)
                        spawn = candidate;
                }
            }
            return new SpawnPoint { position = spawn.position, rotation = spawn.rotation };
        }
    }
}
