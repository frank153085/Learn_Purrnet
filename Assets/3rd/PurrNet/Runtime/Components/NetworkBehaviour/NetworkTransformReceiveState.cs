using System.Runtime.CompilerServices;
using PurrNet.Modules;

namespace PurrNet
{
    internal enum NTPlaybackMode : byte { Buffered, Snap, Resume, Blend, Predict }

    // Generation, packet order and the most recent pose have different lifetimes.
    // A reliable reset can change the stream without discarding the currently rendered pose.
    internal struct NetworkTransformReceiveState
    {
        private enum GenerationSource : byte
        {
            Unknown,
            Observed,
            Authoritative
        }

        private GenerationSource _source;
        private byte _generation;
        private long _order;
        private bool _hasOrder;
        private NetworkTransformState _previous;
        private bool _hasPrevious;

        public NetworkTransformData latest;
        public bool hasLivePose;

        // A mid-stream absolute should blend. If the old timeline was discarded,
        // start that blend from the pose still displayed by the observer.
        public readonly NTPlaybackMode ChoosePlayback(bool adaptive, bool absolute, bool hasAnchor)
        {
            if (!adaptive) return NTPlaybackMode.Buffered;
            if (!absolute) return NTPlaybackMode.Predict;
            if (!hasLivePose) return NTPlaybackMode.Snap;
            return hasAnchor ? NTPlaybackMode.Blend : NTPlaybackMode.Resume;
        }

        public void ResetStream()
        {
            _source = GenerationSource.Unknown;
            _hasOrder = false;
            _hasPrevious = false;
        }

        public void InvalidateSample() => _hasPrevious = false;

        public bool AdoptGeneration(byte generation)
        {
            bool alreadyAhead = _source != GenerationSource.Unknown && _hasOrder && generation == _generation;
            _generation = generation;
            _source = GenerationSource.Authoritative;
            if (!alreadyAhead)
            {
                _hasOrder = false;
                _hasPrevious = false;
            }
            return !alreadyAhead;
        }

        // Resolve generation before checking the parent. An entry with a missing parent
        // may start a new generation, but must not consume its packet order.
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool AcceptGeneration(byte generation, bool absolute) =>
            AcceptGeneration(generation, absolute, out _);

        public bool AcceptGeneration(byte generation, bool absolute, out bool replacedStream)
        {
            replacedStream = false;
            if (_source != GenerationSource.Unknown)
            {
                int difference = (sbyte)(generation - _generation);
                if (difference == 0)
                    return true;
                if (difference < 0 && (_source == GenerationSource.Authoritative || !absolute || difference >= -8))
                    return false;
                replacedStream = true;
            }
            else
                _source = GenerationSource.Observed;

            _generation = generation;
            _hasOrder = false;
            _hasPrevious = false;
            return true;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool ShouldApply(long order) => NTUnreliable.ShouldApplyOrder(_hasOrder, _order, order);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public NetworkTransformVelocity DeriveVelocity(in NetworkTransformState state, ushort senderTick,
            ushort previousTick, out int gap)
        {
            gap = _hasPrevious && state.SameFrame(_previous) ? (short)(senderTick - previousTick) : 0;
            return gap >= 1 && gap <= NTUnreliable.ADAPTIVE_MAX_BACKFILL
                ? NetworkTransformVelocity.Derive(_previous, state, gap)
                : default;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void Commit(in NetworkTransformState state, long order)
        {
            _order = order;
            _hasOrder = true;
            latest = state.data;
            _previous = state;
            _hasPrevious = true;
            hasLivePose = true;
        }
    }
}
