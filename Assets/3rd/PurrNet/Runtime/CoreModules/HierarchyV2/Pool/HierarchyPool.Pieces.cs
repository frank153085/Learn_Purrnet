using System.Collections.Generic;
using PurrNet.Pooling;
using UnityEngine;

namespace PurrNet.Modules
{
    public partial class HierarchyPool
    {
        // Queues keep reuse order. A separate membership set prevents duplicate returns across keys.
        [DontPack]
        private readonly struct IdlePieces
        {
            private readonly Dictionary<PrefabPieceID, Queue<GameObject>> _queues;
            private readonly HashSet<GameObject> _members;
            private readonly HashSet<GameObject> _toDestroy;
            public readonly Transform parent;

            public IdlePieces(Transform parent)
            {
                this.parent = parent;
                _queues = new();
                _members = new();
                _toDestroy = new();
            }

            public int Count(PrefabID prefabId)
            {
                int count = 0;

                foreach (var (pid, queue) in _queues)
                {
                    if (pid.prefabId == prefabId)
                        count += queue.Count;
                }

                return count;
            }

            public bool TryGetQueue(PrefabPieceID id, out Queue<GameObject> queue) =>
                _queues.TryGetValue(id, out queue);

            private Queue<GameObject> GetOrCreateQueue(PrefabPieceID id)
            {
                if (!_queues.TryGetValue(id, out var queue))
                {
                    queue = QueuePool<GameObject>.Instantiate();
                    _queues.Add(id, queue);
                }

                return queue;
            }

            public void Store(PrefabPieceID id, NetworkIdentity identity, bool deactivate)
            {
                var queue = GetOrCreateQueue(id);
                // Disabling or reparenting may run user code. Publish the piece only afterwards.
                if (deactivate)
                    identity.gameObject.SetActive(false);
                identity.transform.SetParent(parent, false);

                Enqueue(identity.gameObject, queue);
            }

            public void StoreScenePiece(PrefabPieceID id, NetworkIdentity identity, GameObject target)
            {
                var queue = GetOrCreateQueue(id);
                if (target.activeSelf)
                    target.SetActive(false);
                identity.transform.SetParent(parent, false);
                Enqueue(target, queue);
            }

            private void Enqueue(GameObject instance, Queue<GameObject> queue)
            {
                if (instance && _members.Add(instance))
                    queue.Enqueue(instance);
            }

            public bool TryTake(Queue<GameObject> queue, out GameObject instance)
            {
                while (queue.TryDequeue(out instance))
                {
                    _members.Remove(instance);
                    if (!instance)
                        continue;

                    _toDestroy.Remove(instance);
                    return true;
                }

                return false;
            }

            // Non-poolable pieces may still be claimed while reconstructing the current prototype.
            public void MarkTemporary(GameObject instance) => _toDestroy.Add(instance);

            public void DestroyUnclaimed()
            {
                int c = _toDestroy.Count;

                if (c == 0)
                    return;

                foreach (var go in _toDestroy)
                {
                    if (go)
                        UnityProxy.DestroyImmediateDirectly(go);
                }

                _toDestroy.Clear();
            }

            public void Clear()
            {
                foreach (var (_, queue) in _queues)
                    QueuePool<GameObject>.Destroy(queue);
                _queues.Clear();
                _members.Clear();
            }
        }

        // Scene pieces stay live until claimed or reconciled. Their queues can contain stale entries.
        [DontPack]
        private readonly struct ActiveScenePieces
        {
            private readonly Dictionary<PrefabPieceID, Queue<GameObject>> _queues;
            private readonly HashSet<GameObject> _unclaimed;

            public static ActiveScenePieces Create() => new(new HashSet<GameObject>());

            private ActiveScenePieces(HashSet<GameObject> unclaimed)
            {
                _unclaimed = unclaimed;
                _queues = new();
            }

            public void Register(NetworkIdentity identity)
            {
                if (!identity)
                    return;

                var pieceIdentity = identity.transform.GetComponent<NetworkIdentity>();
                if (!pieceIdentity || pieceIdentity.prefabId >= 0)
                    return;

                var target = pieceIdentity.gameObject;
                if (!_unclaimed.Add(target))
                    return;

                var pid = new PrefabPieceID(pieceIdentity.scopedPrefabId, pieceIdentity.componentIndex);
                if (!_queues.TryGetValue(pid, out var queue))
                {
                    queue = QueuePool<GameObject>.Instantiate();
                    _queues.Add(pid, queue);
                }

                queue.Enqueue(target);
            }

            public void Reconcile(in IdlePieces idle)
            {
                if (_unclaimed.Count == 0)
                {
                    ClearQueues();
                    return;
                }

                var pieces = ListPool<GameObject>.Instantiate();
                foreach (var piece in _unclaimed)
                {
                    if (piece)
                        pieces.Add(piece);
                }

                pieces.Sort((left, right) => GetDepth(right.transform).CompareTo(GetDepth(left.transform)));

                for (var i = 0; i < pieces.Count; i++)
                {
                    var piece = pieces[i];
                    if (!piece || !_unclaimed.Remove(piece))
                        continue;

                    ReturnUnclaimed(piece, idle);
                }

                ListPool<GameObject>.Destroy(pieces);
                _unclaimed.Clear();
                ClearQueues();
            }

            private static int GetDepth(Transform transform)
            {
                var depth = 0;
                while (transform)
                {
                    depth++;
                    transform = transform.parent;
                }

                return depth;
            }

            public bool TryClaim(PrefabPieceID pid, out GameObject instance)
            {
                if (!_queues.TryGetValue(pid, out var queue))
                {
                    instance = null;
                    return false;
                }

                while (queue.Count > 0)
                {
                    if (queue.TryDequeue(out instance) && instance && _unclaimed.Remove(instance))
                        return true;
                }

                instance = null;
                return false;
            }

            private void ReturnUnclaimed(GameObject target, in IdlePieces idle)
            {
                if (!target || !target.TryGetComponent<NetworkIdentity>(out var identity))
                    return;

                DetachAdoptedDirectChildren(identity.transform, identity.transform.parent);

                if (!identity.shouldBePooled)
                {
                    UnityProxy.DestroyDirectly(target);
                    return;
                }

                var pid = new PrefabPieceID(identity.scopedPrefabId, identity.componentIndex);
                idle.StoreScenePiece(pid, identity, target);
            }

            private void DetachAdoptedDirectChildren(Transform root, Transform safeParent)
            {
                using var directChildren = DisposableList<TransformIdentityPair>.Create(16);
                GetDirectChildren(root, directChildren);

                for (var i = 0; i < directChildren.Count; i++)
                {
                    var child = directChildren[i].identity;
                    if (!child)
                        continue;

                    var target = child.gameObject;
                    if (_unclaimed.Contains(target))
                        continue;

                    child.transform.SetParent(safeParent, true);
                }
            }

            private void ClearQueues()
            {
                foreach (var (_, queue) in _queues)
                    QueuePool<GameObject>.Destroy(queue);

                _queues.Clear();
            }

            public void Clear()
            {
                ClearQueues();
                _unclaimed.Clear();
            }
        }
    }
}
