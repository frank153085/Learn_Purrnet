using System;
using System.Collections.Generic;
using UnityEngine;

namespace PurrNet
{
    public partial class NetworkIdentity
    {
        // Host roles enter and leave separately. Shared callbacks observe the count
        // before a spawn completes and after a despawn starts.
        [DontPack]
        private struct SpawnLifecycle
        {
            private int _spawnedCount;
            private bool _wasEarlySpawned;
            private Queue<Action> _pending;

            public bool isFullySpawned => _spawnedCount > 0;
            public bool canClearModules => _spawnedCount == 0;

            public void Enqueue(Action action)
            {
                _pending ??= new Queue<Action>();
                _pending.Enqueue(action);
            }

            public void ClearPendingSpawns()
            {
                _spawnedCount = 0;
                _pending?.Clear();
            }

            public void ResetEarlySpawn() => _wasEarlySpawned = false;

            public void NotifyEarlySpawn(NetworkIdentity identity, bool asServer)
            {
                try
                {
                    identity.OnEarlySpawn(asServer);
                }
                catch (Exception e)
                {
                    Debug.LogException(e);
                }

                for (int i = 0; i < identity._moduleRegistry.registered.Count; i++)
                {
                    try
                    {
                        identity._moduleRegistry.registered[i].OnEarlySpawn(asServer);
                    }
                    catch (Exception e)
                    {
                        Debug.LogException(e);
                    }
                }

                if (!_wasEarlySpawned)
                {
                    try
                    {
                        identity.OnEarlySpawn();
                    }
                    catch (Exception e)
                    {
                        Debug.LogException(e);
                    }

                    for (int i = 0; i < identity._moduleRegistry.registered.Count; i++)
                    {
                        try
                        {
                            identity._moduleRegistry.registered[i].OnEarlySpawn();
                        }
                        catch (Exception e)
                        {
                            Debug.LogException(e);
                        }
                    }

                    _wasEarlySpawned = true;
                }
            }

            public void NotifySpawn(NetworkIdentity identity, bool asServer)
            {
                try
                {
                    identity.OnSpawned(asServer);
                }
                catch (Exception e)
                {
                    Debug.LogException(e);
                }

                for (int i = 0; i < identity._moduleRegistry.registered.Count; i++)
                {
                    try
                    {
                        identity._moduleRegistry.registered[i].OnSpawn(asServer);
                    }
                    catch (Exception e)
                    {
                        Debug.LogException(e);
                    }
                }

                if (_spawnedCount == 0)
                {
                    // Drain newly enqueued work too. An exception leaves the remaining queue intact.
                    while (_pending is { Count: > 0 })
                        _pending.Dequeue().Invoke();

                    try
                    {
                        identity.OnSpawned();
                    }
                    catch (Exception e)
                    {
                        Debug.LogException(e);
                    }

                    for (int i = 0; i < identity._moduleRegistry.registered.Count; i++)
                    {
                        try
                        {
                            identity._moduleRegistry.registered[i].OnSpawn();
                        }
                        catch (Exception e)
                        {
                            Debug.LogException(e);
                        }
                    }
                }

                _spawnedCount++;
            }

            public void NotifyDespawn(NetworkIdentity identity, bool asServer)
            {
                --_spawnedCount;
                _wasEarlySpawned = false;

                try
                {
                    identity.OnDespawned(asServer);
                }
                catch (Exception e)
                {
                    Debug.LogException(e);
                }

                for (int i = 0; i < identity._moduleRegistry.registered.Count; i++)
                {
                    try
                    {
                        identity._moduleRegistry.registered[i].OnDespawned(asServer);
                    }
                    catch (Exception e)
                    {
                        Debug.LogException(e);
                    }
                }

                if (_spawnedCount == 0)
                {
                    try
                    {
                        identity.OnDespawned();
                    }
                    catch (Exception e)
                    {
                        Debug.LogException(e);
                    }

                    for (int i = 0; i < identity._moduleRegistry.registered.Count; i++)
                    {
                        try
                        {
                            identity._moduleRegistry.registered[i].OnDespawned();
                        }
                        catch (Exception e)
                        {
                            Debug.LogException(e);
                        }
                    }
                }
            }
        }
    }
}
