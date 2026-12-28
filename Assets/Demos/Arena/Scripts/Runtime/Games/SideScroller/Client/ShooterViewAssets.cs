using UnityEngine;

namespace LearnPurrnet.Arena
{
    // Attached to the client build's network map during scene processing.
    public sealed class ShooterViewAssets : MonoBehaviour
    {
        public ArenaRoomView prefab;
#if UNITY_EDITOR
        public static ArenaRoomView EditorPrefab()
        {
            const string path = "Assets/Demos/Arena/Prefabs/DuelView.prefab";
            var root = UnityEditor.AssetDatabase.LoadAssetAtPath<GameObject>(path);
            if (!root || !root.TryGetComponent<ArenaRoomView>(out var view))
                throw new System.InvalidOperationException($"Missing ArenaRoomView at {path}");
            return view;
        }
#endif
    }
}
