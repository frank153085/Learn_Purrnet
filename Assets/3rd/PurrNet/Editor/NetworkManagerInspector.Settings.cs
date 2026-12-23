using PurrNet.Transports;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace PurrNet.Editor
{
    public partial class NetworkManagerInspector
    {
        // Bind the existing root properties once. Prefab overrides and shared references keep their original paths.
        private readonly struct StartupFields
        {
            private readonly SerializedProperty _startServerFlags;
            private readonly SerializedProperty _startClientFlags;
            private readonly SerializedProperty _cookieScope;

            public StartupFields(SerializedObject owner)
            {
                _startServerFlags = owner.FindProperty(nameof(_startServerFlags));
                _startClientFlags = owner.FindProperty(nameof(_startClientFlags));
                _cookieScope = owner.FindProperty(nameof(_cookieScope));
            }

            public void Draw()
            {
                EditorGUILayout.PropertyField(_startServerFlags);
                EditorGUILayout.PropertyField(_startClientFlags);

                if (NetworkManager.areFlagsDisabled)
                {
                    EditorGUILayout.HelpBox(
                        "Auto start flags are globally disabled via NetworkManager.DisableFlags(). " +
                        "The server/client will NOT auto start until a matching number of EnableFlags() calls are made.",
                        MessageType.Warning);
                }
                EditorGUILayout.PropertyField(_cookieScope);
            }
        }

        private readonly struct ConnectionFields
        {
            private readonly SerializedObject _owner;
            private readonly SerializedProperty _dontDestroyOnLoad;
            private readonly SerializedProperty _transport;
            private readonly SerializedProperty _networkPrefabs;
            private readonly SerializedProperty _addressableNetworkPrefabs;
            private readonly SerializedProperty _networkAssets;
            private readonly SerializedProperty _networkRules;
            private readonly SerializedProperty _visibilityRules;
            private readonly SerializedProperty _authenticator;

            public ConnectionFields(SerializedObject owner)
            {
                _owner = owner;
                _dontDestroyOnLoad = owner.FindProperty(nameof(_dontDestroyOnLoad));
                _transport = owner.FindProperty(nameof(_transport));
                _networkPrefabs = owner.FindProperty(nameof(_networkPrefabs));
                _addressableNetworkPrefabs = owner.FindProperty(nameof(_addressableNetworkPrefabs));
                _networkAssets = owner.FindProperty(nameof(_networkAssets));
                _networkRules = owner.FindProperty(nameof(_networkRules));
                _visibilityRules = owner.FindProperty(nameof(_visibilityRules));
                _authenticator = owner.FindProperty(nameof(_authenticator));
            }

            public void DrawInitialSetup()
            {
                GUILayout.Label("Network Rules", EditorStyles.boldLabel, GUILayout.ExpandWidth(true));
                const string description = "Set the network rules of your network manager. This can be changed later. ";
                GUILayout.Label(description, new GUIStyle(GUI.skin.label) { wordWrap = true });
                GUILayout.Space(10);
                GUI.backgroundColor = Color.yellow;
                EditorGUILayout.PropertyField(_networkRules, new GUIContent("Network Rules"));
                _owner.ApplyModifiedProperties();
            }

            public void Draw(NetworkManager manager)
            {
                bool isRunning = manager && (manager.isClient || manager.isServer);
                GUI.enabled = !isRunning;

                EditorGUILayout.PropertyField(_dontDestroyOnLoad);
                EditorGUILayout.PropertyField(_transport);
                DrawNetworkPrefabs();
                if (_addressableNetworkPrefabs != null)
                    DrawAddressableNetworkPrefabs();
                DrawNetworkAssets();
                EditorGUILayout.PropertyField(_networkRules);
                EditorGUILayout.PropertyField(_visibilityRules);
                EditorGUILayout.PropertyField(_authenticator);

                GUI.enabled = true;
            }

            private void DrawNetworkPrefabs()
            {
                EditorGUILayout.BeginHorizontal();
                if (DrawAssetField(_networkPrefabs, true))
                    CreateNewNetworkPrefabs();
                EditorGUILayout.EndHorizontal();
            }

            private void DrawNetworkAssets()
            {
                EditorGUILayout.BeginHorizontal();
                if (DrawAssetField(_networkAssets))
                    CreateNewNetworkAssets();
                EditorGUILayout.EndHorizontal();
            }

            private void DrawAddressableNetworkPrefabs()
            {
#if ADDRESSABLES_PURRNET_SUPPORT
                EditorGUILayout.BeginHorizontal();
                if (DrawAssetField(_addressableNetworkPrefabs))
                    CreateNewAddressableNetworkPrefabs();
                EditorGUILayout.EndHorizontal();
#else
                EditorGUILayout.PropertyField(_addressableNetworkPrefabs);
#endif
            }

            private static bool DrawAssetField(SerializedProperty property, bool highlightMissing = false)
            {
                Color originalBgColor = GUI.backgroundColor;
                if (highlightMissing && property.objectReferenceValue == null)
                    GUI.backgroundColor = Color.yellow;
                EditorGUILayout.PropertyField(property);
                GUI.backgroundColor = originalBgColor;
                return property.objectReferenceValue == null && GUILayout.Button("New", GUILayout.Width(50));
            }

            private void CreateNewNetworkPrefabs()
            {
                string folderPath = "Assets";
                Object prefabsFolder = null;
                string[] prefabsFolders = AssetDatabase.FindAssets("t:Folder Prefabs");

                foreach (string guid in prefabsFolders)
                {
                    string path = AssetDatabase.GUIDToAssetPath(guid);
                    if ((path.ToLower().EndsWith("/prefabs") || path.ToLower().EndsWith("/_prefabs")) &&
                        path.Split('/').Length == 2)
                    {
                        folderPath = path;
                        prefabsFolder = AssetDatabase.LoadAssetAtPath<Object>(path);
                        break;
                    }
                }

                var networkPrefabs = ScriptableObject.CreateInstance<NetworkPrefabs>();

                if (prefabsFolder != null)
                {
                    networkPrefabs.folder = prefabsFolder;
                }

                SaveAndAssign(_networkPrefabs, networkPrefabs, $"{folderPath}/NetworkPrefabs.asset");
            }

            private void SaveAndAssign(SerializedProperty property, ScriptableObject asset, string path)
            {
                AssetDatabase.CreateAsset(asset, AssetDatabase.GenerateUniqueAssetPath(path));
                AssetDatabase.SaveAssets();
                property.objectReferenceValue = asset;
                _owner.ApplyModifiedProperties();
                EditorGUIUtility.PingObject(asset);
            }

            private void CreateNewNetworkAssets()
            {
                SaveAndAssign(_networkAssets, ScriptableObject.CreateInstance<NetworkAssets>(),
                    "Assets/NetworkAssets.asset");
            }

#if ADDRESSABLES_PURRNET_SUPPORT
            private void CreateNewAddressableNetworkPrefabs()
            {
                SaveAndAssign(_addressableNetworkPrefabs, ScriptableObject.CreateInstance<AddressableNetworkPrefabs>(),
                    "Assets/AddressableNetworkPrefabs.asset");
            }
#endif
        }

        private readonly struct RuntimeFields
        {
            private readonly SerializedProperty _tickRate;
            private readonly SerializedProperty _maxTicksPerFrame;
            private readonly SerializedProperty _mtuExceededBehaviour;
            private readonly SerializedProperty _stopPlayingOnDisconnect;
            private readonly SerializedProperty _patchLingeringProcessBug;

            public RuntimeFields(SerializedObject owner)
            {
                _tickRate = owner.FindProperty(nameof(_tickRate));
                _maxTicksPerFrame = owner.FindProperty(nameof(_maxTicksPerFrame));
                _mtuExceededBehaviour = owner.FindProperty(nameof(_mtuExceededBehaviour));
                _stopPlayingOnDisconnect = owner.FindProperty(nameof(_stopPlayingOnDisconnect));
                _patchLingeringProcessBug = owner.FindProperty(nameof(_patchLingeringProcessBug));
            }

            public void Draw(NetworkManager manager)
            {
                bool isDisconnected = manager.serverState == ConnectionState.Disconnected &&
                                      manager.clientState == ConnectionState.Disconnected;

                GUI.enabled = isDisconnected;
                EditorGUI.BeginChangeCheck();
                EditorGUILayout.IntSlider(_tickRate, 1, 128, new GUIContent("Tick Rate"));
                EditorGUILayout.PropertyField(_maxTicksPerFrame);
                EditorGUILayout.PropertyField(_mtuExceededBehaviour, new GUIContent("MTU Exceeded Behaviour"));
                EditorGUILayout.PropertyField(_stopPlayingOnDisconnect);
                EditorGUILayout.PropertyField(_patchLingeringProcessBug);
                GUI.enabled = true;
            }
        }
    }
}
