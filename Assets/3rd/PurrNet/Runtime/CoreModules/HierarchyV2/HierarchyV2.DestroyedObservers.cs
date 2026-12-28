using System.Collections.Generic;
using PurrNet.Pooling;

namespace PurrNet.Modules
{
    public partial class HierarchyV2
    {
        // A destruction can cancel a transaction covering other identities. Keep its
        // working sets local to this call so a callback can destroy a different root.
        private readonly struct DestroyedObservers
        {
            private readonly HierarchyV2 _hierarchy;
            private readonly NetworkIdentity _identity;

            public DestroyedObservers(HierarchyV2 hierarchy, NetworkIdentity identity)
            {
                _hierarchy = hierarchy;
                _identity = identity;
            }

            private bool canSend => _hierarchy._enabled && !_hierarchy._isDisposed &&
                                    _hierarchy._asServer && _hierarchy._playersManager != null;

            public void Notify(NetworkID id)
            {
                if (!_hierarchy._asyncObservers.HasActive)
                {
                    if (canSend && _identity.observers.Count != 0)
                        SendToObservers(id);
                    return;
                }

                CancelTransactions();
                _hierarchy._asyncObservers.RemoveFailedRoot(id);
            }

            private void SendToObservers(NetworkID id)
            {
                var players = _hierarchy._playersManager;
                using var targets = DisposableList<PlayerID>.Create(_identity.observers);
                if (players.localPlayerId.HasValue)
                    targets.Remove(players.localPlayerId.Value);
                if (targets.Count > 0)
                    players.Send(targets, new DespawnPacket { sceneId = _hierarchy._sceneId, parentId = id });
            }

            private void CancelTransactions()
            {
                using var destroyed = DisposableList<NetworkIdentity>.Create();
                GetComponentsInChildren(_identity.gameObject, destroyed.list);
                using var targets = DisposableList<PlayerID>.Create(_identity.observers);
                foreach (var member in destroyed.list)
                {
                    if (!member)
                        continue;
                    AddMissing(targets.list, member.observers);
                    AddMissing(targets.list, member.pendingObservers);
                }

                // The target order is observable. Reuse the same three lists across
                // players, returning them even if an observer or a send throws.
                using var cancelled = DisposableList<NetworkIdentity>.Create();
                using var removed = DisposableList<NetworkIdentity>.Create();
                using var failed = DisposableList<NetworkIdentity>.Create();
                for (var i = targets.Count - 1; i >= 0; i--)
                {
                    var player = targets[i];
                    cancelled.Clear();
                    removed.Clear();
                    failed.Clear();
                    _hierarchy._asyncObservers.ConsumeFailedRoots(player, destroyed.list, failed.list);
                    _hierarchy._asyncObservers.CancelIntersecting(player, destroyed.list, null, cancelled.list, removed.list);

                    foreach (var member in removed.list)
                    {
                        if (member && member != _identity)
                            _hierarchy.OnObserverChanged(player, member, false);
                    }

                    if (canSend && _hierarchy._playersManager.localPlayerId != player)
                        SendCancelledRoots(player, cancelled.list, failed.list);
                }
            }

            private static void AddMissing(List<PlayerID> targets, IReadOnlyList<PlayerID> observers)
            {
                for (int i = 0; i < observers.Count; i++)
                {
                    var player = observers[i];
                    if (!targets.Contains(player))
                        targets.Add(player);
                }
            }

            private void SendCancelledRoots(PlayerID player, List<NetworkIdentity> cancelled, List<NetworkIdentity> failed)
            {
                bool covered = false;
                foreach (var root in cancelled)
                {
                    if (!root)
                        continue;
                    covered |= _identity.transform.IsChildOf(root.transform);
                    _hierarchy.SendDespawnPacket(player, root, false);
                }

                // Failed roots were already despawned when the negative Ready arrived.
                foreach (var root in failed)
                {
                    if (root && _identity.transform.IsChildOf(root.transform))
                        return;
                }

                if (!covered)
                    _hierarchy.SendDespawnPacket(player, _identity, false);
            }
        }
    }
}
