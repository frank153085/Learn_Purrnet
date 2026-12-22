using UnityEngine;

namespace PurrNet
{
    // latest follows the component, current is the sample gathered for a tick, and
    // captured is the wire-ready version with unsynchronized channels masked out.
    internal struct NetworkTransformSendState
    {
        public NetworkTransformState latest;
        public NetworkTransformState current;
        public NetworkTransformState captured;
        public NetworkTransformData lastSentDelta;

        private Vector3 _rawPosition;
        private Quaternion _rawRotation;
        private Vector3 _rawScale;
        private bool _hasCapture;
        public bool hasRawPose;
        public bool canReuseCapture;

        public uint revision { get; private set; }
        public byte generation { get; private set; }
        public uint epoch { get; private set; }

        public void BumpGeneration()
        {
            generation++;
            epoch++;
        }

        public bool MatchesRawPose(Vector3 position, Quaternion rotation, Vector3 scale)
        {
            return hasRawPose && position.Equals(_rawPosition) && rotation.Equals(_rawRotation) && scale.Equals(_rawScale);
        }

        public void Invalidate()
        {
            hasRawPose = false;
            canReuseCapture = false;
        }

        public void RememberRawPose(Vector3 position, Quaternion rotation, Vector3 scale)
        {
            _rawPosition = position;
            _rawRotation = rotation;
            _rawScale = scale;
            hasRawPose = true;
            canReuseCapture = false;
        }

        public void ChangeFrame(NetworkTransformFrame frame, NetworkID parentId)
        {
            latest.frame = frame;
            latest.parentId = parentId;
            canReuseCapture = false;
        }

        // A standalone GatherState can run without capturing. Only the combined
        // gather/capture path can reuse the sample on a subsequent idle tick.
        public void GatherForCapture()
        {
            current = latest;
            canReuseCapture = true;
        }

        public void Capture(in NetworkTransformState state)
        {
            if (_hasCapture && captured.Equals(state))
                return;

            captured = state;
            revision++;
            _hasCapture = true;
        }
    }
}
