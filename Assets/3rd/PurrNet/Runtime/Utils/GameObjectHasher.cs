using System.Collections.Generic;
using System.Text;
using PurrNet.Pooling;
using PurrNet.Utils;
using UnityEngine;

namespace PurrNet
{
    public static class GameObjectHasher
    {
        public static StringBuilder ComputeStringRecursive(GameObject obj)
        {
            var sb = new StringBuilder();

            using var scratch = DisposableList<Component>.Create();
            AppendHierarchy(obj, sb, scratch.list);
            return sb;
        }

        private static void AppendHierarchy(GameObject obj, StringBuilder sb, List<Component> components)
        {
            sb.Append(obj.name);

            obj.GetComponents(components);
            sb.Append(components.Count);

            foreach (var component in components)
            {
                if (component)
                    sb.Append(component.GetType().FullName);
            }

            var childCount = obj.transform.childCount;
            sb.Append(childCount);
            for (var i = 0; i < childCount; i++)
            {
                var child = obj.transform.GetChild(i);
                AppendHierarchy(child.gameObject, sb, components);
            }
        }

        public static uint ComputeHashRecursive(GameObject obj)
        {
            return Hasher.Hash(ComputeStringRecursive(obj).ToString());
        }
    }
}
