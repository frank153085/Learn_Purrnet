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
        private Transform _cachedParent;
        private NetworkIdentity _cachedParentIdentity;
        private bool _hasCapture;
        public bool hasRawPose;
        public bool canReuseCapture;

        public uint revision;
        public byte generation;
        public uint epoch;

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

        // The shared send queue detects revisions during tick gathering. A frame change
        // captured immediately must still be visible to that next gather.
        public void RequireNextCapture()
        {
            _hasCapture = false;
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

        public void RefreshLatestFrame(Transform parent, bool syncParent)
        {
            // Cache only the component lookup. Its spawn state and ID can change
            // without a transform change, including while the child is at rest.
            if (!ReferenceEquals(parent, _cachedParent))
            {
                _cachedParent = parent;
                _cachedParentIdentity = parent && parent.TryGetComponent<NetworkIdentity>(out var found) ? found : null;
            }

            var identity = _cachedParentIdentity;
            NetworkTransformFrame frame;
            NetworkID parentId;
            if (syncParent && identity && identity.isSpawned && identity.id.HasValue)
            {
                frame = NetworkTransformFrame.LocalIdentity;
                parentId = identity.id.Value;
            }
            else
            {
                frame = parent ? NetworkTransformFrame.LocalStatic : NetworkTransformFrame.World;
                parentId = default;
            }

            if (frame != latest.frame || !parentId.Equals(latest.parentId))
                ChangeFrame(frame, parentId);
        }

        public void RefreshCurrentFrame(Transform parent, bool syncParent)
        {
            RefreshLatestFrame(parent, syncParent);
            current.frame = latest.frame;
            current.parentId = latest.parentId;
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
