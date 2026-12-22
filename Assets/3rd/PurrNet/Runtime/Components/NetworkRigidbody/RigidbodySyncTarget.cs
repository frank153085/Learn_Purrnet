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

        public void Adopt(in TimestampedSnapshot snapshot)
        {
            Set(snapshot.position, snapshot.rotation, snapshot.linearVelocity, snapshot.angularVelocity,
                snapshot.parent, snapshot.positionFrame);
        }
    }
}
