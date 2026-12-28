using System.Collections.Generic;
using PurrNet.Pooling;

namespace PurrNet.Modules
{
    public partial class HierarchyV2
    {
        // A destruction can cancel a transaction covering other identities. Keep its
        // working sets local to this call so a callback can destroy a different root.
        private bool canNotifyDestroyed => _enabled && !_isDisposed && _asServer && _playersManager != null;

        private void NotifyDestroyedObservers(NetworkIdentity identity, NetworkID id)
        {
            if (!_asyncObservers.HasActive)
            {
                if (!canNotifyDestroyed || identity.observers.Count == 0)
                    return;
                using var recipients = DisposableList<PlayerID>.Create(identity.observers);
                if (_playersManager.localPlayerId.HasValue)
                    recipients.Remove(_playersManager.localPlayerId.Value);
                if (recipients.Count > 0)
                    _playersManager.Send(recipients, new DespawnPacket { sceneId = _sceneId, parentId = id });
                return;
            }

            using var destroyed = DisposableList<NetworkIdentity>.Create();
            GetComponentsInChildren(identity.gameObject, destroyed.list);
            using var targets = DisposableList<PlayerID>.Create(identity.observers);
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
                _asyncObservers.ConsumeFailedRoots(player, destroyed.list, failed.list);
                _asyncObservers.CancelIntersecting(player, destroyed.list, null, cancelled.list, removed.list);

                foreach (var member in removed.list)
                {
                    if (member && member != identity)
                        OnObserverChanged(player, member, false);
                }

                if (canNotifyDestroyed && _playersManager.localPlayerId != player &&
                    !SendCancelledRoots(player, identity, cancelled.list, failed.list, batched: false))
                    SendDespawnPacket(player, identity, false);
            }
            _asyncObservers.RemoveFailedRoot(id);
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
    }
}
