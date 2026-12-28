using UnityEngine;

namespace PurrNet
{
    // One observer's adaptive render timeline. Owns the sample history and both kinds of
    // smoothing: changes of the predicted trajectory and transitions between parent frames.
    internal struct NetworkTransformPlayback
    {
        private const float RENDER_RATE_GAIN = 0.2f;
        private const float RENDER_RATE_MAX_SLOWDOWN = 0.5f;
        private const float RENDER_RATE_MAX_CATCHUP = 1f;
        private const int ADAPTIVE_RENDER_BUFFER_TICKS = 1;
        private const float SEAM_OFFSET_DECAY = 0.8f;

        private enum Phase : byte
        {
            Empty,
            Buffered,
            Playing,
            Resting
        }

        private struct Anchor
        {
            public NetworkTransformState state;
            public NetworkTransformVelocity velocity;
            public ushort tick;
        }

        private Phase _phase;
        private Anchor _anchor;
        private Anchor _previous;
        private bool _hasPrevious;
        private uint _anchorLocalTick;
        private uint _lastRenderTick;
        private float _renderRel;
        private bool _hasTimeline;
        private NetworkTransformState _lastOutput;
        private NetworkTransformReceiveHistory _history;
        private NetworkTransformCorrection _correction;

        private NetworkTransformFrame _lastSampleFrame;
        private NetworkID _lastSampleParentId;
        private Vector3 _lastSampleWorldPos;
        private Vector3 _seamOffset;
        private bool _hasLastSample;

        public bool hasAnchor => _phase != Phase.Empty;
        public bool needsRender => _phase == Phase.Buffered || _phase == Phase.Playing;
        public float seamMagnitude => _seamOffset.magnitude;

        public void Wake()
        {
            if (hasAnchor)
                _phase = Phase.Buffered;
        }

        public void ClearSmoothing()
        {
            _hasPrevious = false;
            _correction.Clear();
            _hasLastSample = false;
            _seamOffset = Vector3.zero;
        }

        public void Reset()
        {
            _phase = Phase.Empty;
            _hasTimeline = false;
            _history.Clear();
            ClearSmoothing();
        }

        public void ReleaseHistory() => _history.Release();

        // Track all accepted packets, even when the adaptive strategy is temporarily disabled.
        public ushort senderTick { get; private set; }

        public void AdvanceSenderTick(ushort tick)
        {
            if (_hasTimeline)
                _renderRel -= (short)(tick - senderTick);
            senderTick = tick;
        }

        public void SetAnchor(in NetworkTransformState state, in NetworkTransformVelocity velocity, uint localTick)
        {
            if (hasAnchor)
            {
                _previous = _anchor;
                _hasPrevious = true;
            }

            _anchor.state = state;
            _anchor.velocity = velocity;
            _anchor.tick = senderTick;
            _anchorLocalTick = localTick;
            _phase = Phase.Buffered;
        }

        public void RecordSample(ushort tick, in NetworkTransformState state) => _history.Push(tick, state);

        public void SeedCorrection(in NetworkTransformState state, Vector3 positionOffset, Quaternion rotationOffset)
        {
            _correction.Seed(state, positionOffset, rotationOffset);
        }

        public bool TryRender(NetworkTransform source, uint localTick, ushort vouchedTick, bool hasVouched,
            out NetworkTransformState state)
        {
            state = default;
            if (!needsRender || (_hasTimeline && _lastRenderTick == localTick))
                return false;

            _lastRenderTick = localTick;
            int spacing = source.adaptiveSendSpacing;
            var strategy = source.activeStrategy;
            float targetRel = AdvanceClock(localTick, vouchedTick, hasVouched, spacing);
            int relFloor = Mathf.FloorToInt(_renderRel);
            float fraction = _renderRel - relFloor;
            ushort tick = (ushort)(senderTick + relFloor);
            Sample(relFloor, tick, spacing, strategy, out var target);
            if (fraction > 0f)
            {
                Sample(relFloor + 1, (ushort)(tick + 1), spacing, strategy, out var next);
                if (next.SameFrame(target))
                    target = NetworkTransformVelocity.Lerp(target, next, fraction);
            }

            if (_hasPrevious)
            {
                CorrectTrajectory(target, tick, fraction, spacing, strategy);
                _hasPrevious = false;
            }

            if (_correction.active)
            {
                var manager = source.networkManager;
                float delta = manager && manager.tickModule != null ? manager.tickModule.tickDelta : 1f / 30f;
                _correction.Tick(ref target, delta);
            }

            if (source.adaptiveDebugDumpEnabled)
            {
                string vouchRel = hasVouched ? ((short)(vouchedTick - senderTick)).ToString() : "na";
                string newestRel = _history.count > 0 ? ((short)(_history.newestTick - senderTick)).ToString() : "na";
                source.DebugDumpLine(
                    $"render,localTick={localTick},anchor={senderTick},rel={_renderRel:F2},target={targetRel:F2}," +
                    $"vouchRel={vouchRel},newestRel={newestRel},recvCount={_history.count},extrap={relFloor >= 0}," +
                    $"corr={_correction.weight:F3},corrPosMag={_correction.positionMagnitude:F4}," +
                    $"pos={NetworkTransform.DebugPos(target)}");
            }

            if (_phase == Phase.Playing && !_correction.active && _renderRel >= spacing &&
                _seamOffset.Equals(Vector3.zero) && target.Equals(_lastOutput))
            {
                _phase = Phase.Resting;
                return false;
            }

            _lastOutput = target;
            _phase = Phase.Playing;
            state = target;
            return true;
        }

        private float AdvanceClock(uint localTick, ushort vouchedTick, bool hasVouched, int spacing)
        {
            long maxAhead = spacing;
            float targetRel;

            if (hasVouched)
            {
                targetRel = (short)(vouchedTick - senderTick) - ADAPTIVE_RENDER_BUFFER_TICKS;
            }
            else
            {
                int age = Mathf.Max(0, unchecked((int)(localTick - _anchorLocalTick)));
                targetRel = age - spacing;
            }

            if (targetRel > maxAhead)
                targetRel = maxAhead;

            if (!_hasTimeline || Mathf.Abs(targetRel - _renderRel) > maxAhead + spacing)
            {
                _renderRel = targetRel;
                _hasTimeline = true;
            }
            else
            {
                float rate = 1f + Mathf.Clamp((targetRel - _renderRel) * RENDER_RATE_GAIN,
                    -RENDER_RATE_MAX_SLOWDOWN, RENDER_RATE_MAX_CATCHUP);
                _renderRel += rate;
                if (_renderRel > maxAhead)
                    _renderRel = maxAhead;
            }

            return targetRel;
        }

        private void Sample(int relativeTick, ushort tick, int spacing, NetworkTransformSyncStrategy strategy,
            out NetworkTransformState state)
        {
            if (relativeTick < 0)
                state = _history.Sample(tick, spacing, strategy, _anchor.state);
            else if (!_history.TryExtrapolate(0, tick, strategy, out state))
                state = NetworkTransformVelocity.Predict(_anchor.state, _anchor.velocity, relativeTick);
        }

        // Compare both trajectories at the same fractional sender tick, once per new anchor.
        private void CorrectTrajectory(in NetworkTransformState target, ushort tick, float fraction,
            int spacing, NetworkTransformSyncStrategy strategy)
        {
            if (!_previous.state.SameFrame(_anchor.state) || !target.SameFrame(_anchor.state))
                return;

            int age = (short)(tick - _previous.tick);
            if (age <= 0)
                return;

            age = Mathf.Min(age, 2 * spacing);
            SamplePrevious(tick, age, strategy, out var old);
            if (fraction > 0f)
            {
                SamplePrevious((ushort)(tick + 1), age + 1, strategy, out var next);
                if (next.SameFrame(old))
                    old = NetworkTransformVelocity.Lerp(old, next, fraction);
            }

            if (old.SameFrame(target))
                _correction.Capture(old, target);
        }

        private void SamplePrevious(ushort tick, int age, NetworkTransformSyncStrategy strategy,
            out NetworkTransformState state)
        {
            if (!_history.TryExtrapolate(1, tick, strategy, out state))
                state = NetworkTransformVelocity.Predict(_previous.state, _previous.velocity, age);
        }

        // Compare positions in world space when the parent changes. The caller writes the
        // result back in the current frame only while an offset is actually being applied.
        public bool BlendFrameChange(in NetworkTransformState state, ref Vector3 world)
        {
            if (_hasLastSample &&
                (state.frame != _lastSampleFrame || !state.parentId.Equals(_lastSampleParentId)))
                // The last displayed position already includes the previous blend.
                _seamOffset = _lastSampleWorldPos - world;

            _lastSampleFrame = state.frame;
            _lastSampleParentId = state.parentId;
            bool adjusted = _seamOffset.sqrMagnitude > 0.000001f;
            if (adjusted)
            {
                _seamOffset *= SEAM_OFFSET_DECAY;
                world += _seamOffset;
            }
            else
                _seamOffset = Vector3.zero;

            _lastSampleWorldPos = world;
            _hasLastSample = true;
            return adjusted;
        }
    }
}
