using UnityEngine;

namespace PurrNet
{
    public partial class StatisticsManager
    {
        // Read the manager's live settings without a second copy of its serialized fields.
        [DontPack]
        private struct StatisticsOverlay
        {
            private const int PADDING = 10;

            private GUIStyle _labelStyle;
            private bool _labelStyleInitialized;
            private StatisticsConnectionLabels _connections;
            public StatisticsTextCache labels;

            public static StatisticsOverlay Create() => new StatisticsOverlay
            {
                labels = StatisticsTextCache.Create(),
                _connections = StatisticsConnectionLabels.Create()
            };

            public void EnsureLabelStyle(StatisticsManager stats, bool reset = false)
            {
                if (reset)
                    _labelStyleInitialized = false;

                if (_labelStyleInitialized && _labelStyle != null)
                {
                    _labelStyle.fontSize = Mathf.RoundToInt(stats.fontSize);
                    _labelStyle.normal.textColor = stats.textColor;
                    _labelStyle.alignment = (stats.placement == StatisticsPlacement.TopRight || stats.placement == StatisticsPlacement.BottomRight)
                        ? TextAnchor.UpperRight
                        : TextAnchor.UpperLeft;
                    return;
                }

                _labelStyle = new GUIStyle
                {
                    fontSize = Mathf.RoundToInt(stats.fontSize),
                    normal = { textColor = stats.textColor },
                    alignment = (stats.placement == StatisticsPlacement.TopRight || stats.placement == StatisticsPlacement.BottomRight)
                        ? TextAnchor.UpperRight
                        : TextAnchor.UpperLeft
                };
                _labelStyleInitialized = true;
            }

            public void Draw(StatisticsManager stats)
            {
                var requiredTarget = Application.isEditor ? StatisticsDisplayTarget.Editor : StatisticsDisplayTarget.Build;
                if ((stats._displayTarget & requiredTarget) == 0)
                    return;

                if (stats.placement == StatisticsPlacement.None || (!stats.connectedClient && !stats.connectedServer))
                    return;

                EnsureLabelStyle(stats);
                if ((stats._displayType & StatisticsDisplayType.Connection) != 0)
                    _connections.Refresh(stats);
                labels.Update(stats.ping, stats.jitter, stats.packetLoss, stats.upload, stats.download);

                var labelWidth = GetStatsWidth(stats);
                var position = GetPosition(stats, labelWidth);
                Rect rect = new(position.x, position.y, labelWidth, stats.LineHeight);

                if ((stats._displayType & StatisticsDisplayType.Connection) != 0)
                {
                    if (stats.connectedClient)
                        _connections.Draw(ref rect, _connections.clientText, stats.LineHeight);

                    if (stats.connectedServer)
                        _connections.Draw(ref rect, _connections.serverText, stats.LineHeight);
                }

                if (stats.connectedClient && (stats._displayType & StatisticsDisplayType.Ping) != 0)
                {
                    GUI.Label(rect, labels.ping, _labelStyle);
                    rect.y += stats.LineHeight;
                    GUI.Label(rect, labels.jitter, _labelStyle);
                    rect.y += stats.LineHeight;
                    GUI.Label(rect, labels.packetLoss, _labelStyle);
                    rect.y += stats.LineHeight;
                }

                if ((stats._displayType & StatisticsDisplayType.Usage) != 0)
                {
                    GUI.Label(rect, labels.upload, _labelStyle);
                    rect.y += stats.LineHeight;
                    GUI.Label(rect, labels.download, _labelStyle);
                    rect.y += stats.LineHeight;
                }

                if (stats.connectedClient && (stats._displayType & StatisticsDisplayType.ServerStats) != 0)
                {
                    GUI.Label(rect, "Server Stats:", _labelStyle);
                    rect.y += stats.LineHeight;
                    GUI.Label(rect, labels.maxFps, _labelStyle);
                    rect.y += stats.LineHeight;
                    GUI.Label(rect, labels.avgFps, _labelStyle);
                    rect.y += stats.LineHeight;
                    GUI.Label(rect, labels.minFps, _labelStyle);
                    rect.y += stats.LineHeight;
                }

                if ((stats._displayType & StatisticsDisplayType.Version) != 0)
                    GUI.Label(rect, labels.GetVersion(NetworkManager.version), _labelStyle);
            }

            private float GetStatsWidth(StatisticsManager stats)
            {
                float width = 200f;
                if ((stats._displayType & StatisticsDisplayType.Connection) != 0)
                    width = _connections.MeasureWidth(stats, _labelStyle, width);

                return Mathf.Min(width, Mathf.Max(1f, Screen.width - 2 * PADDING));
            }

            private Vector2 GetPosition(StatisticsManager stats, float labelWidth)
            {
                var x = stats.placement switch
                {
                    StatisticsPlacement.TopLeft or StatisticsPlacement.BottomLeft => PADDING,
                    _ => Screen.width - labelWidth - PADDING
                };

                var y = stats.placement switch
                {
                    StatisticsPlacement.TopLeft or StatisticsPlacement.TopRight => PADDING,
                    _ => Screen.height - GetStatsHeight(stats, labelWidth) - PADDING
                };

                return new Vector2(x, y);
            }

            private int GetStatsHeight(StatisticsManager stats, float labelWidth)
            {
                int lines = 0;
                float connectionHeight = 0f;

                if ((stats._displayType & StatisticsDisplayType.Connection) != 0)
                {
                    if (stats.connectedClient)
                        connectionHeight += _connections.MeasureHeight(_connections.clientText, labelWidth, stats.LineHeight);
                    if (stats.connectedServer)
                        connectionHeight += _connections.MeasureHeight(_connections.serverText, labelWidth, stats.LineHeight);
                }

                if (stats.connectedClient && (stats._displayType & StatisticsDisplayType.Ping) != 0)
                    lines += 3;

                if ((stats._displayType & StatisticsDisplayType.Usage) != 0)
                    lines += 2;

                if (stats.connectedClient && (stats._displayType & StatisticsDisplayType.ServerStats) != 0)
                    lines += 4;

                if ((stats._displayType & StatisticsDisplayType.Version) != 0)
                    lines++;

                return Mathf.CeilToInt(connectionHeight + stats.LineHeight * lines);
            }
        }
    }
}
