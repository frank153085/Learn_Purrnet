#if UNITY_EDITOR || ARENA_DEV
using System;
using System.Diagnostics;

namespace PurrNet.Prediction
{
    public partial class PredictionManager
    {
        public Action<string, long> stageMeasured;
        public Action<long> onSnapshotPrepared;
        partial void StartMeasurement(ref long stamp)
        {
            if (stageMeasured != null) stamp = Stopwatch.GetTimestamp();
        }
        partial void EndMeasurement(string stage, long stamp)
        {
            if (stamp == 0) return;
            stageMeasured?.Invoke(stage, Stopwatch.GetTimestamp() - stamp);
            if (stage == "SnapshotPrepare") onSnapshotPrepared?.Invoke(stamp);
        }
    }
}
#endif
