using UnityEngine;

namespace PurrNet
{
    [DontPack]
    internal struct StatisticsConnectionLabels
    {
        private const float CONNECTION_WIDTH_MARGIN = 2f;

        private string _lastClientConnectionDescription;
        private string _lastServerConnectionDescription;
        private float _nextConnectionRefresh;
        private bool _cachedConnectedClient;
        private bool _cachedConnectedServer;
        private GUIContent _connectionContent;
        private GUIStyle _connectionLabelStyle;

        public string clientText { get; private set; }
        public string serverText { get; private set; }

        public static StatisticsConnectionLabels Create() => new StatisticsConnectionLabels
        {
            clientText = "Client: Disconnected",
            serverText = "Server: Disconnected",
            _connectionContent = new GUIContent()
        };

        public void Refresh(StatisticsManager stats)
        {
            if (Time.unscaledTime < _nextConnectionRefresh &&
                stats.connectedClient == _cachedConnectedClient && stats.connectedServer == _cachedConnectedServer)
                return;

            _nextConnectionRefresh = Time.unscaledTime + Mathf.Max(0.05f, stats.checkInterval);
            _cachedConnectedClient = stats.connectedClient;
            _cachedConnectedServer = stats.connectedServer;

            var clientDescription = stats.clientConnectionDescription;
            if (clientDescription != _lastClientConnectionDescription)
            {
                _lastClientConnectionDescription = clientDescription;
                clientText = "Client: " + clientDescription;
            }

            var serverDescription = stats.serverConnectionDescription;
            if (serverDescription != _lastServerConnectionDescription)
            {
                _lastServerConnectionDescription = serverDescription;
                serverText = "Server: " + serverDescription;
            }
        }

        public float MeasureWidth(StatisticsManager stats, GUIStyle labelStyle, float width)
        {
            _connectionLabelStyle ??= new GUIStyle(labelStyle)
            {
                wordWrap = true,
                clipping = TextClipping.Clip
            };
            _connectionLabelStyle.fontSize = labelStyle.fontSize;
            _connectionLabelStyle.alignment = labelStyle.alignment;
            _connectionLabelStyle.normal.textColor = labelStyle.normal.textColor;

            if (stats.connectedClient)
            {
                _connectionContent.text = clientText;
                width = Mathf.Max(width, Mathf.Ceil(_connectionLabelStyle.CalcSize(_connectionContent).x) + CONNECTION_WIDTH_MARGIN);
            }

            if (stats.connectedServer)
            {
                _connectionContent.text = serverText;
                width = Mathf.Max(width, Mathf.Ceil(_connectionLabelStyle.CalcSize(_connectionContent).x) + CONNECTION_WIDTH_MARGIN);
            }

            return width;
        }

        public float MeasureHeight(string text, float width, float lineHeight)
        {
            _connectionContent.text = text;
            var measureWidth = Mathf.Max(1f, width - CONNECTION_WIDTH_MARGIN);
            return Mathf.Ceil(Mathf.Max(lineHeight, _connectionLabelStyle.CalcHeight(_connectionContent, measureWidth)));
        }

        public void Draw(ref Rect rect, string text, float lineHeight)
        {
            rect.height = MeasureHeight(text, rect.width, lineHeight);
            GUI.Label(rect, text, _connectionLabelStyle);
            rect.y += rect.height;
            rect.height = lineHeight;
        }
    }
}
