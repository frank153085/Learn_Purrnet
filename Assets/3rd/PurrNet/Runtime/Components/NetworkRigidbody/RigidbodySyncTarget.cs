using PurrNet.Packing;
using Unity.Mathematics;
using UnityEngine;

namespace PurrNet
{
    // The target can be predicted or interpolated independently of the last sent pose.
    [DontPack]
    internal struct RigidbodySyncTarget
    {
        public double3 position;
        public RigidbodyPositionFrame positionFrame;
        public Quaternion rotation;
        public Vector3 linearVelocity;
        public Vector3 angularVelocity;
        /// <summary>Parent required by a ParentLocal target, even if Unity later destroys it.</summary>
        public Transform parent;

        public static RigidbodySyncTarget Create() => new RigidbodySyncTarget
        {
            positionFrame = RigidbodyPositionFrame.World,
            rotation = Quaternion.identity
        };

        public void Set(double3 position, Quaternion rotation, Vector3 linearVelocity, Vector3 angularVelocity,
            Transform parent, RigidbodyPositionFrame positionFrame)
        {
            this.position = position;
            this.rotation = rotation;
            this.linearVelocity = linearVelocity;
            this.angularVelocity = angularVelocity;
            this.parent = parent;
            this.positionFrame = positionFrame;
        }

        public readonly RigidbodyStateData Encode(NetworkIdentity identity, bool soft, double time, uint sequence = 0)
        {
            bool absolute = positionFrame == RigidbodyPositionFrame.Absolute;
            return new RigidbodyStateData
            {
                position = absolute ? default : (CompressedVector3)new Vector3((float)position.x, (float)position.y, (float)position.z),
                absolutePosition = absolute ? position : default,
                positionFrame = positionFrame,
                rotation = rotation,
                linearVelocity = linearVelocity,
                angularVelocity = angularVelocity,
                parent = identity,
                isSoftParent = soft,
                time = time,
                sequence = sequence
            };
        }

        public readonly bool IsSettled(float threshold)
        {
            threshold = Mathf.Max(0f, threshold);
            return linearVelocity.sqrMagnitude < threshold * threshold && angularVelocity.sqrMagnitude < threshold * threshold;
        }

        public void Adopt(in TimestampedSnapshot snapshot)
        {
            Set(snapshot.position, snapshot.rotation, snapshot.linearVelocity, snapshot.angularVelocity,
                snapshot.parent, snapshot.positionFrame);
        }
    }
}
