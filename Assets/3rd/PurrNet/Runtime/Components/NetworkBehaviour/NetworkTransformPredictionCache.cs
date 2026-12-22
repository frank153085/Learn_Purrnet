using System.Runtime.CompilerServices;
using PurrNet.Modules;

namespace PurrNet
{
    // Each transform owns its prediction results. Strategies may be shared by many transforms.
    internal struct NetworkTransformPredictionCache
    {
        // The one-tick skip decision is reused by peers with the same immediate history.
        private ushort _skipCacheFrom;
        private ushort _skipCacheCurrent;
        private ushort _skipCachePrev;
        private bool _skipCacheHasPrev;
        private bool _skipCacheResult;
        private bool _hasSkipCache;

        // Extending an extrapolation also depends on the older sample and both presence flags.
        private ushort _from;
        private ushort _previous;
        private ushort _previousPrevious;
        private byte _flags;
        private ushort _through;
        private bool _verified;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool CanSkip(NetworkTransform transform, NTLastAdaptiveWrite lastWrite, ushort currentTick,
            in NetworkTransformState current)
        {
            if (_hasSkipCache && _skipCacheFrom == lastWrite.tick && _skipCacheCurrent == currentTick &&
                _skipCacheHasPrev == lastWrite.hasPrev && _skipCachePrev == lastWrite.prevTick)
                return _skipCacheResult;

            _skipCacheResult = transform.activeStrategy.CanSkip(transform, lastWrite, currentTick, current);
            _skipCacheFrom = lastWrite.tick;
            _skipCacheCurrent = currentTick;
            _skipCachePrev = lastWrite.prevTick;
            _skipCacheHasPrev = lastWrite.hasPrev;
            _hasSkipCache = true;
            return _skipCacheResult;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public int FirstStep(ushort fromTick, NTLastAdaptiveWrite history, byte chainFlags, int gap)
        {
            if (!_verified || _from != fromTick || _previous != history.prevTick ||
                _previousPrevious != history.prevPrevTick || _flags != chainFlags)
                return 1;

            // The endpoint is rechecked even if the previous run covered the entire interval.
            int done = (short)(_through - fromTick);
            if (done >= gap)
                return gap;
            return done >= 1 ? done + 1 : 1;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void Record(ushort fromTick, NTLastAdaptiveWrite history, byte chainFlags, ushort currentTick)
        {
            _from = fromTick;
            _previous = history.prevTick;
            _previousPrevious = history.prevPrevTick;
            _flags = chainFlags;
            _through = currentTick;
            _verified = true;
        }
    }
}
