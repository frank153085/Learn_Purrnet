using UnityEngine;

namespace PurrNet
{
    // Strategy selection is valid before spawn. Buffer sizes and send spacing
    // can only be updated once the role has a tick source.
    [DontPack]
    internal struct NetworkTransformStrategyState
    {
        private static readonly NetworkTransformDefaultStrategy[] Defaults = CreateDefaults();

        public NetworkTransformSyncStrategy custom;
        public NetworkTransformSyncStrategy active { get; private set; }
        public int spacing { get; private set; }

        public static NetworkTransformStrategyState Create() => new() { spacing = 2 };

        private static NetworkTransformDefaultStrategy[] CreateDefaults()
        {
            var strategies = new NetworkTransformDefaultStrategy[4];
            for (int i = 0; i < strategies.Length; i++)
            {
                strategies[i] = new NetworkTransformDefaultStrategy();
                strategies[i].ApplyLevel((AdaptiveSyncLevel)(i + 1));
            }

            return strategies;
        }

        public void Select(AdaptiveSyncLevel level)
        {
            active = level == AdaptiveSyncLevel.Off
                ? null
                : custom ?? Defaults[Mathf.Clamp((int)level, 1, Defaults.Length) - 1];
        }

        public void ResolveBufferSizes(int tickRate, int minimum, out int minSize, out int maxSize,
            int configuredMaximum = 0)
        {
            if (active == null)
            {
                minSize = Mathf.Max(1, minimum);
                maxSize = Mathf.CeilToInt(tickRate * 0.15f) * 2;
                // Keep the tick-derived cap unless it prevents the buffer from filling.
                if (maxSize < minSize)
                    maxSize = Mathf.Max(minSize, configuredMaximum);
                return;
            }

            minSize = 1;
            maxSize = 2;
            spacing = Mathf.Clamp(Mathf.RoundToInt(tickRate * active.maxSendInterval),
                2, NetworkTransformCaptureHistory.Capacity - 2);
        }
    }
}
