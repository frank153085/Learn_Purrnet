using System.Collections.Generic;
using PurrNet.Transports;
using UnityEditor;
using UnityEngine;

namespace PurrNet.Editor
{
    [CustomEditor(typeof(NetworkManager), true)]
    public partial class NetworkManagerInspector : OptionalInspector
    {
        private static readonly string[] _editorAttributesExcludedProperties =
        {
            "m_Script", "_startServerFlags", "_startClientFlags", "_stopPlayingOnDisconnect", "_cookieScope",
            "_dontDestroyOnLoad", "_networkPrefabs", "_addressableNetworkPrefabs", "_networkAssets", "_networkRules",
            "_authenticator", "_transport", "_tickRate", "_maxTicksPerFrame", "_visibilityRules",
            "_mtuExceededBehaviour", "_patchLingeringProcessBug"
        };

        protected override string[] editorAttributesExcludedProperties => _editorAttributesExcludedProperties;

        private SerializedProperty _scriptProp;
        private StartupFields _startup;
        private ConnectionFields _connection;
        private RuntimeFields _runtime;

        private bool _showStatusFoldout = true;
        private bool _showPlayersFoldout;
        private readonly Dictionary<object, bool> _playerFoldouts = new Dictionary<object, bool>();

        // Cache for performance
        private NetworkManager _networkManager;
        private ConnectionState _lastServerState;
        private ConnectionState _lastClientState;
        private int _lastPlayerCount;
        private float _nextRepaintTime;
        private const float REPAINT_INTERVAL = 0.5f; // Repaint every 500ms

        private void OnEnable()
        {
            _scriptProp = serializedObject.FindProperty("m_Script");
            _startup = new StartupFields(serializedObject);
            _connection = new ConnectionFields(serializedObject);
            _runtime = new RuntimeFields(serializedObject);

            _networkManager = (NetworkManager)target;

            // Only update when playing
            EditorApplication.playModeStateChanged += OnPlayModeStateChanged;
        }

        protected override void OnDisable()
        {
            EditorApplication.playModeStateChanged -= OnPlayModeStateChanged;
            EditorApplication.update -= CheckForStateChanges;
            base.OnDisable();
        }

        private void OnPlayModeStateChanged(PlayModeStateChange state)
        {
            if (state == PlayModeStateChange.EnteredPlayMode)
            {
                EditorApplication.update += CheckForStateChanges;
            }
            else if (state == PlayModeStateChange.ExitingPlayMode)
            {
                EditorApplication.update -= CheckForStateChanges;
            }
        }

        private void CheckForStateChanges()
        {
            if (_networkManager == null) return;

            bool needsRepaint = false;

            if (_lastServerState != _networkManager.serverState)
            {
                _lastServerState = _networkManager.serverState;
                needsRepaint = true;
            }

            if (_lastClientState != _networkManager.clientState)
            {
                _lastClientState = _networkManager.clientState;
                needsRepaint = true;
            }

            if (_lastPlayerCount != _networkManager.playerCount)
            {
                _lastPlayerCount = _networkManager.playerCount;
                needsRepaint = true;
            }

            if (needsRepaint || Time.realtimeSinceStartup >= _nextRepaintTime)
            {
                Repaint();
                _nextRepaintTime = Time.realtimeSinceStartup + REPAINT_INTERVAL;
            }
        }

        public override void OnInspectorGUI()
        {
            if (_networkManager == null)
                _networkManager = (NetworkManager)target;

            if (_networkManager.networkRules == null)
            {
                _connection.DrawInitialSetup();
                return;
            }

            serializedObject.Update();

            DrawHeaderSection(_networkManager, _scriptProp);

            if (Application.isPlaying)
                RenderStartStopButtons(_networkManager);

            _startup.Draw();
            _connection.Draw(_networkManager);
            _runtime.Draw(_networkManager);

            if (Application.isPlaying)
                _showStatusFoldout = EditorGUILayout.Foldout(_showStatusFoldout, "Status");

            if (_showStatusFoldout)
                DrawStatusFoldout();

            serializedObject.ApplyModifiedProperties();
        }

        public static void DrawHeaderSection(INetworkManager manager, SerializedProperty scriptProp)
        {
            bool willStartServer = manager.shouldAutoStartServer;
            bool willStartClient = manager.shouldAutoStartClient;
            string status = InConsensus(manager) ? "CONSENSUS" :
                willStartClient && willStartServer ? "HOST" :
                willStartClient ? "CLIENT" :
                willStartServer ? "SERVER" : "NONE";

            if (scriptProp != null)
            {
                GUI.enabled = false;
                EditorGUILayout.PropertyField(scriptProp, true);
                GUI.enabled = true;
            }

            GUI.color = willStartClient && willStartServer ? Color.green :
                willStartClient ? Color.blue :
                willStartServer ? Color.red : Color.white;
            GUILayout.BeginVertical("box");
            GUI.color = Color.white;
            EditorGUILayout.LabelField($"During play mode this instance will start as a <b>{status}</b>",
                new GUIStyle(GUI.skin.label) { richText = true });
            GUILayout.EndVertical();
        }

        private void DrawStatusFoldout()
        {
            if (!_networkManager.isServer && !_networkManager.isClient)
                return;

            if (_networkManager.players == null)
                return;

            EditorGUILayout.BeginVertical("box");

            EditorGUILayout.LabelField("Server State:", _networkManager.serverState.ToString());
            EditorGUILayout.LabelField("Client State:", _networkManager.clientState.ToString());
            EditorGUILayout.LabelField("Player Count:", _networkManager.playerCount.ToString());

            var players = _networkManager.players;
            if (players != null && players.Count > 0)
            {
                DrawPlayersSection(players);
            }
            else
            {
                EditorGUILayout.LabelField("No players connected.");
            }

            EditorGUILayout.EndVertical();
        }

        private void DrawPlayersSection(IReadOnlyCollection<PlayerID> players)
        {
            _showPlayersFoldout = EditorGUILayout.Foldout(_showPlayersFoldout, $"Players ({players.Count})");
            if (!_showPlayersFoldout) return;

            foreach (var playerId in players)
            {
                EditorGUI.indentLevel++;
                if (!_playerFoldouts.ContainsKey(playerId))
                    _playerFoldouts[playerId] = false;

                _playerFoldouts[playerId] = EditorGUILayout.Foldout(_playerFoldouts[playerId], $"Player: {playerId}");
                if (_playerFoldouts[playerId])
                {
                    DrawPlayerDetails(playerId);
                }

                EditorGUI.indentLevel--;
            }
        }

        private void DrawPlayerDetails(PlayerID playerId)
        {
            if (InConsensus(_networkManager))
            {
                EditorGUILayout.LabelField(_networkManager.localPlayer == playerId ? "Local player" : "Remote player");
                return;
            }
            EditorGUI.indentLevel++;
            EditorGUILayout.LabelField("Owned Objects:",
                _networkManager.GetAllPlayerOwnedIds(playerId, _networkManager.isServer).Count.ToString());

            if (!_networkManager.isServer)
            {
                EditorGUI.indentLevel--;
                return;
            }

            if (_networkManager.TryGetPlayerScenes(playerId, out var scenes) && scenes.Length > 0)
            {
                DrawPlayerScenes(playerId, scenes);
            }
            else
            {
                EditorGUILayout.LabelField("Scenes:", "None");
            }

            EditorGUI.indentLevel--;
        }

        private void DrawPlayerScenes(PlayerID player, SceneID[] scenes)
        {
            EditorGUILayout.LabelField("Scenes (SceneId):");
            foreach (var sceneId in scenes)
            {
                if (!_networkManager.TryGetScene(sceneId, out var scene))
                    continue;

                bool loaded = _networkManager.scenePlayersModule.IsPlayerLoadedInScene(player, sceneId);

                EditorGUI.indentLevel++;
                EditorGUILayout.LabelField($"- {scene.name}; ID: {sceneId}; Loaded: {loaded})");
                EditorGUI.indentLevel--;
            }
        }

        private static bool InConsensus(INetworkManager manager) =>
            manager is NetworkManager net && net.transport is PurrTransport p && p.consensus;

        public static void RenderStartStopButtons(INetworkManager manager)
        {
            GUILayout.BeginHorizontal();
            GUI.enabled = Application.isPlaying;

            if (InConsensus(manager))
            {
                if (manager.clientState == ConnectionState.Disconnected)
                {
                    if (GUILayout.Button("Create Room")) ((NetworkManager)manager).StartHost();
                    if (GUILayout.Button("Join Room")) manager.StartClient();
                }
                else if (GUILayout.Button(manager.clientState == ConnectionState.Connecting ? "Cancel" : "Leave Room"))
                    manager.StopClient();
                GUI.enabled = true;
                GUILayout.EndHorizontal();
                return;
            }

            RenderServerButton(manager);
            RenderClientButton(manager);

            GUI.color = Color.white;
            GUI.enabled = true;
            GUILayout.EndHorizontal();

#if PURRNET_CONNECTION_DEBUG
            GUILayout.BeginHorizontal();

            // draw buttons for all actions, independnt of state
            if (GUILayout.Button("Start Server", GUILayout.Width(10), GUILayout.ExpandWidth(true)))
                manager.StartServer();

            if (GUILayout.Button("Stop Server", GUILayout.Width(10), GUILayout.ExpandWidth(true)))
                manager.StopServer();

            if (GUILayout.Button("Start Client", GUILayout.Width(10), GUILayout.ExpandWidth(true)))
                manager.StartClient();

            if (GUILayout.Button("Stop Client", GUILayout.Width(10), GUILayout.ExpandWidth(true)))
                manager.StopClient();

            GUILayout.EndHorizontal();
#endif
        }

        private static void RenderServerButton(INetworkManager manager)
        {
            switch (manager.serverState)
            {
                case ConnectionState.Disconnected:
                    GUI.color = Color.white;
                    if (GUILayout.Button("Start Server", GUILayout.Width(10), GUILayout.ExpandWidth(true)))
                        manager.StartServer();
                    break;
                case ConnectionState.Disconnecting:
                    GUI.color = new Color(1f, 0.5f, 0f);
                    GUI.enabled = false;
                    GUILayout.Button("Stopping Server", GUILayout.Width(10), GUILayout.ExpandWidth(true));
                    break;
                case ConnectionState.Connecting:
                    GUI.color = Color.yellow;
                    GUI.enabled = false;
                    GUILayout.Button("Starting Server", GUILayout.Width(10), GUILayout.ExpandWidth(true));
                    break;
                case ConnectionState.Connected:
                    GUI.color = Color.green;
                    if (GUILayout.Button("Stop Server", GUILayout.Width(10), GUILayout.ExpandWidth(true)))
                        manager.StopServer();
                    break;
            }


        }

        private static void RenderClientButton(INetworkManager manager)
        {
            switch (manager.clientState)
            {
                case ConnectionState.Disconnected:
                    GUI.color = Color.white;
                    if (GUILayout.Button("Start Client", GUILayout.Width(10), GUILayout.ExpandWidth(true)))
                        manager.StartClient();
                    break;
                case ConnectionState.Disconnecting:
                    GUI.color = new Color(1f, 0.5f, 0f);
                    GUI.enabled = false;
                    GUILayout.Button("Stopping Client", GUILayout.Width(10), GUILayout.ExpandWidth(true));
                    break;
                case ConnectionState.Connecting:
                    GUI.color = Color.yellow;
                    GUI.enabled = false;
                    GUILayout.Button("Starting Client", GUILayout.Width(10), GUILayout.ExpandWidth(true));
                    break;
                case ConnectionState.Connected:
                    GUI.color = Color.green;
                    if (GUILayout.Button("Stop Client", GUILayout.Width(10), GUILayout.ExpandWidth(true)))
                        manager.StopClient();
                    break;
            }
        }
    }
}
