using PurrNet.Transports;
using UnityEngine;

namespace PurrNet
{
    public partial class StatisticsManager
    {
        [System.NonSerialized] private ServerFrameRateWindow _frameRate = ServerFrameRateWindow.Create();

        private string _cachedServerAvgFpsText = "Avg FPS: 0";
        private string _cachedServerMaxFpsText = "Max FPS: 0";
        private string _cachedServerMinFpsText = "Min FPS: 0";
        
        private int _cachedServerAvg = -1;
        private int _cachedServerMax = -1;
        private int _cachedServerMin = -1;
        
        private (int min, int avg, int max) _lastServerStats;
        private bool _dirtyServerStats;
        
        private void ServerSubscribe_ServerStats()
        {
            
        }

        private void ClientSubscribe_ServerStats()
        {
            _playersClientBroadcaster?.Subscribe<ServerStatsPacket>(ReceiveServerStats);
        }

        private void ServerUnsubscribe_ServerStats()
        {
            
        }

        private void ServerStatsUpdate()
        {
            if (!_networkManager.isServer)
                return;

            float now = Time.unscaledTime;
            float fps = 1f / Time.unscaledDeltaTime;
            if (!_frameRate.TrySample(now, fps, out var avg, out var maxInt, out var minInt))
                return;

            _playersServerBroadcaster?.SendToAll(new ServerStatsPacket { avgFps = avg, maxFps = maxInt, minFpx = minInt }, Channel.Unreliable);
        }

        private void ClientUnsubscribe_ServerStats()
        {
            _playersClientBroadcaster?.Unsubscribe<ServerStatsPacket>(ReceiveServerStats);
        }

        private void ReceiveServerStats(PlayerID player, ServerStatsPacket data, bool asServer)
        {
            _lastServerStats.avg = data.avgFps;
            _lastServerStats.max = data.maxFps;
            _lastServerStats.min = data.minFpx;
            _dirtyServerStats = true;
        }

        private void UpdateCachedStrings_ServerStats()
        {
            if (!_dirtyServerStats) return;
            _dirtyServerStats = false;

            if (_lastServerStats.max != _cachedServerMax)
            {
                _cachedServerMax = _lastServerStats.max;
                _cachedServerMaxFpsText = FormatStat("Max FPS: ", _lastServerStats.max, "");
            }

            if (_lastServerStats.avg != _cachedServerAvg)
            {
                _cachedServerAvg = _lastServerStats.avg;
                _cachedServerAvgFpsText = FormatStat("Avg FPS: ", _lastServerStats.avg, "");
            }

            if (_lastServerStats.min != _cachedServerMin)
            {
                _cachedServerMin = _lastServerStats.min;
                _cachedServerMinFpsText = FormatStat("Min FPS: ", _lastServerStats.min, "");
            }
        }

        private void ResetStatistics_ServerStats()
        {
            _frameRate.Reset();

            _cachedServerAvg = -1;
            _cachedServerMax = -1;
            _cachedServerMin = -1;
        }

        private struct ServerStatsPacket : Packing.IPackedAuto
        {
            public int avgFps;
            public int maxFps;
            public int minFpx;
        }
    }
}
