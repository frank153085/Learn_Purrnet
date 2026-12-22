using PurrNet.Transports;
using UnityEngine;

namespace PurrNet
{
    public partial class StatisticsManager
    {
        [System.NonSerialized] private ServerFrameRateWindow _frameRate = ServerFrameRateWindow.Create();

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
            _overlay.labels.SetFrameRate(data.avgFps, data.maxFps, data.minFpx);
        }

        private void ResetStatistics_ServerStats()
        {
            _frameRate.Reset();
            _overlay.labels.ResetFrameRate();
        }

        private struct ServerStatsPacket : Packing.IPackedAuto
        {
            public int avgFps;
            public int maxFps;
            public int minFpx;
        }
    }
}
