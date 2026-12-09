#if UNITY_EDITOR || ARENA_DEV
using System;
using System.Diagnostics;

namespace PurrNet.Prediction
{
    public partial class PredictionManager
    {
        public Action<string, long> stageMeasured;
        partial void StartMeasurement(ref long stamp)
        {
            if (stageMeasured != null) stamp = Stopwatch.GetTimestamp();
        }
        partial void EndMeasurement(string stage, long stamp)
        {
            if (stamp != 0) stageMeasured?.Invoke(stage, Stopwatch.GetTimestamp() - stamp);
        }
    }
}
#endif
