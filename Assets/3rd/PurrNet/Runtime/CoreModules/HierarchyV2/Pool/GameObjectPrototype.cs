using System;
using System.Collections.Generic;
using System.Text;
using PurrNet.Pooling;
using UnityEngine;

namespace PurrNet.Modules
{
    public struct GameObjectPrototype : IDisposable
    {
        public Vector3 position;
        public Quaternion rotation;
        public Vector3 scale;
        public NetworkID? parentID;
        public readonly int[] path;
        public readonly int? defaultParentSiblingIndex;
        public DisposableList<GameObjectFrameworkPiece> framework;

        internal bool TryApplyToExisting(GameObject result,
            List<NetworkIdentity> createdNids, out bool shouldActivate)
        {
            shouldActivate = false;
            if (!result || framework.Count == 0 ||
                !result.TryGetComponent<NetworkIdentity>(out var root))
                return false;

            var actual = HierarchyPool.GetFullPrototype(result.transform, null, true);
            try
            {
                if (!HasSameFramework(actual))
                    return false;
            }
            finally
            {
                actual.Dispose();
            }

            var queue = new Queue<NetworkIdentity>();
            queue.Enqueue(root);

            for (var i = 0; i < framework.Count; i++)
            {
                if (queue.Count == 0)
                    return false;

                var pieceRoot = queue.Dequeue();
                if (!pieceRoot)
                    return false;

                var current = framework[i];
                var siblings = ListPool<NetworkIdentity>.Instantiate();
                pieceRoot.gameObject.GetComponents(siblings);

                if (siblings.Count == 0)
                {
                    ListPool<NetworkIdentity>.Destroy(siblings);
                    return false;
                }

                for (var siblingIndex = 0; siblingIndex < siblings.Count; siblingIndex++)
                {
                    var sibling = siblings[siblingIndex];
                    sibling.SetID(new NetworkID(current.id, (ulong)siblingIndex));
                    sibling.parent = i == 0 ? null : sibling.GetNearestParent();
                    sibling.invertedPathToNearestParentArray = current.inversedRelativePath;
                }
                ListPool<NetworkIdentity>.Destroy(siblings);

                var directChildren = pieceRoot.directChildren;
                for (var childIndex = 0; childIndex < directChildren.Count; childIndex++)
                    queue.Enqueue(directChildren[childIndex]);

                current.localTransform.Apply(pieceRoot.transform);
                if (i != 0 && pieceRoot.gameObject.activeSelf != current.isActive)
                    pieceRoot.gameObject.SetActive(current.isActive);
            }

            if (queue.Count != 0)
                return false;

            shouldActivate = framework[0].isActive;
            if (!shouldActivate && result.activeSelf)
                result.SetActive(false);

            if (createdNids != null)
            {
                var ordered = HierarchyPool.GetFullPrototype(result.transform, createdNids, true);
                ordered.Dispose();
            }
            return true;
        }

        internal bool HasSameFramework(GameObjectPrototype actual)
        {
            if (framework.Count != actual.framework.Count)
                return false;

            for (var i = 0; i < framework.Count; i++)
            {
                var a = framework[i];
                var b = actual.framework[i];
                if (!a.pid.Equals(b.pid) || a.childCount != b.childCount ||
                    !HaveMatchingPath(a.inversedRelativePath, b.inversedRelativePath))
                    return false;
            }
            return true;
        }

        private static bool HaveMatchingPath(int[] a, int[] b)
        {
            int aLength = a?.Length ?? 0;
            int bLength = b?.Length ?? 0;
            if (aLength != bLength)
                return false;

            for (var i = 0; i < aLength; i++)
            {
                if (a![i] != b![i])
                    return false;
            }
            return true;
        }

        public GameObjectPrototype(
            Vector3 position,
            Quaternion rotation,
            Vector3 scale,
            NetworkID? parentID,
            int[] path,
            DisposableList<GameObjectFrameworkPiece> framework,
            int? defaultParentSiblingIndex)
        {
            this.position = position;
            this.rotation = rotation;
            this.scale = scale;
            this.framework = framework;
            this.parentID = parentID;
            this.path = path;
            this.defaultParentSiblingIndex = defaultParentSiblingIndex;
        }

        public void Dispose()
        {
            framework.Dispose();
        }

        public GameObjectPrototype Clone()
        {
            // Pieces are immutable and their path arrays are never written after creation, so a
            // clone shares them; it runs once per observer of every spawn.
            var newFramework = DisposableList<GameObjectFrameworkPiece>.Create(framework.Count);
            for (int i = 0; i < framework.Count; i++)
            {
                var piece = framework[i];
                newFramework.Add(piece.inversedRelativePath != null
                    ? piece
                    : new GameObjectFrameworkPiece(piece.localTransform, piece.pid, piece.id, piece.childCount,
                        piece.isActive, Array.Empty<int>()));
            }
            return new GameObjectPrototype(
                position,
                rotation,
                scale,
                parentID,
                path,
                newFramework,
                defaultParentSiblingIndex);
        }

        public override string ToString()
        {
            StringBuilder builder = new();

            if (framework.isDisposed)
            {
                builder.Append($"GameObjectPrototype: DISPOSED\n");
            }
            else
            {
                builder.Append($"GameObjectPrototype: {{\n    ");
                for (int i = 0; i < framework.Count; i++)
                {
                    builder.Append(framework[i]);
                    if (i < framework.Count - 1)
                        builder.Append("\n    ");
                }
                builder.Append("\n}");
            }

            return builder.ToString();
        }
    }
}
