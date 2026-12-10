using UnityEngine;

namespace LearnPurrnet.Arena
{
    // Attached to the client build's network map during scene processing.
    public sealed class ShooterViewAssets : MonoBehaviour
    {
        public ArenaRoomView prefab;
#if UNITY_EDITOR
        public static ArenaRoomView EditorPrefab() =>
            UnityEditor.AssetDatabase.LoadAssetAtPath<GameObject>("Assets/Arena/Prefabs/DuelView.prefab").GetComponent<ArenaRoomView>();
#endif
    }
}
