using System;
using System.Collections.Generic;
using UnityEngine;

namespace PurrNet
{
    public partial class NetworkIdentity
    {
        // Early registration and completion are separate. A cancelled early registration
        // must not consume the other host role's completion or the next manual spawn.
        [DontPack]
        private struct SpawnLifecycle
        {
            [Flags, DontPack]
            private enum CompletedRoles : byte { None = 0, Server = 1, Client = 2 }

            private CompletedRoles _completed;
            private bool _wasEarlySpawned;
            private Queue<Action> _pending;

            public bool isFullySpawned => _completed != CompletedRoles.None;
            public bool canClearModules => !isFullySpawned;

            private static CompletedRoles Role(bool asServer) => asServer ? CompletedRoles.Server : CompletedRoles.Client;
            public bool HasCompleted(bool asServer) => (_completed & Role(asServer)) != 0;

            public void Enqueue(Action action)
            {
                _pending ??= new Queue<Action>();
                _pending.Enqueue(action);
            }

            public void ClearPendingSpawns()
            {
                _completed = CompletedRoles.None;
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

            private void DrainPendingSpawns(NetworkIdentity identity)
            {
                // Callbacks may append more work to this spawn. A failed item is never retried.
                while (_pending is { Count: > 0 })
                {
                    if (!identity) return;
                    var action = _pending.Dequeue();
                    try
                    {
                        action.Invoke();
                    }
                    catch (Exception e)
                    {
                        Debug.LogException(e);
                    }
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
                    if (!identity.IsSpawned(asServer)) return;
                    try
                    {
                        identity._moduleRegistry.registered[i].OnSpawn(asServer);
                    }
                    catch (Exception e)
                    {
                        Debug.LogException(e);
                    }
                }

                if (!isFullySpawned)
                {
                    // DestroyImmediate bypasses hierarchy scheduling and unregisters
                    // the identity synchronously. Its remaining callbacks are stale.
                    if (!identity.IsSpawned(asServer)) return;
                    DrainPendingSpawns(identity);
                    if (!identity || !identity.IsSpawned(asServer)) return;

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
                        if (!identity.IsSpawned(asServer)) return;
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

                if (identity && identity.IsSpawned(asServer))
                    _completed |= Role(asServer);
            }

            public void NotifyDespawn(NetworkIdentity identity, bool asServer)
            {
                bool completed = HasCompleted(asServer);
                _completed &= ~Role(asServer);
                _wasEarlySpawned = false;
                if (!completed && !identity.IsSpawned(!asServer))
                    _pending?.Clear();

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

                if (completed && !isFullySpawned)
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
