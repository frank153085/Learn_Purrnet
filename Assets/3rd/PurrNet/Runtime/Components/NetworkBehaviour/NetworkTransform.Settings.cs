using System;
using PurrNet.Utils;
using UnityEngine;

namespace PurrNet
{
    public sealed partial class NetworkTransform
    {
        [Serializable, DontPack]
        private struct ChannelSettings
        {
            [Tooltip("Whether to sync the position of the transform. And if so, in what space.")]
            [PurrLock] public SyncMode syncPosition;

            [Tooltip("Whether to sync the rotation of the transform. And if so, in what space.")]
            [PurrLock] public SyncMode syncRotation;

            [Tooltip("Whether to sync the scale of the transform.")]
            [PurrLock] public bool syncScale;

            [Tooltip("Whether to sync the parent of the transform. Only works if the parent is a NetworkIdentity.")]
            [PurrLock] public bool syncParent;

            public static ChannelSettings Default => new()
            {
                syncPosition = SyncMode.Local,
                syncRotation = SyncMode.Local,
                syncScale = true,
                syncParent = true
            };

            public readonly void ReadRawPose(Transform source, out Vector3 pos, out Quaternion rot, out Vector3 scale)
            {
                if (syncPosition == syncRotation)
                {
                    switch (syncPosition)
                    {
                        case SyncMode.World:
                            source.GetPositionAndRotation(out pos, out rot);
                            break;
                        case SyncMode.Local:
                            source.GetLocalPositionAndRotation(out pos, out rot);
                            break;
                        case SyncMode.No:
                        default:
                            pos = Vector3.zero;
                            rot = Quaternion.identity;
                            break;
                    }
                }
                else
                {
                    pos = syncPosition switch
                    {
                        SyncMode.World => source.position,
                        SyncMode.Local => source.localPosition,
                        _ => Vector3.zero
                    };

                    rot = syncRotation switch
                    {
                        SyncMode.World => source.rotation,
                        SyncMode.Local => source.localRotation,
                        _ => Quaternion.identity
                    };
                }

                scale = syncScale ? source.localScale : default;
            }
        }

        [Serializable, DontPack]
        private struct InterpolationSettings
        {
            [Tooltip("What to interpolate when syncing the transform.")]
            [PurrLock] public TransformSyncMode interpolateSettings;

            [Tooltip("The minimum amount of buffered ticks to store.\nThis is used for interpolation.")]
            [PurrLock, Min(1)] public int minBufferSize;

            [Tooltip("The maximum amount of buffered ticks to store.\nThis is used for interpolation.")]
            [PurrLock, Min(1)] public int maxBufferSize;

#if UNITY_PHYSICS_3D
            [Tooltip("Applies received movement through an active Character Controller while preserving trigger contacts. The received pose remains authoritative if collisions or Min Move Distance prevent reaching it.")]
            public bool characterControllerPatch;
#endif

            public static InterpolationSettings Default => new()
            {
                interpolateSettings = TransformSyncMode.Position | TransformSyncMode.Rotation | TransformSyncMode.Scale,
                minBufferSize = 1,
                maxBufferSize = 2
            };
        }

        [Serializable, DontPack]
        private struct AuthoritySettings
        {
            [Tooltip("If true, the client can send transform data to the server. If false, the client can't send transform data to the server.")]
            [PurrLock] public bool ownerAuth;

            public InterpolationTiming interpolationTiming;

            [Tooltip("Skips sends while motion stays reconstructible by receivers, reducing bandwidth " +
                     "for steady motion (linear or curved) without adding render delay. More aggressive " +
                     "levels skip more at the cost of reconstruction precision on observers. Erratic " +
                     "motion falls back to normal per-tick syncing automatically. Can be changed at " +
                     "runtime; inspector changes during play replicate to all peers.")]
            [InspectorName("Adaptive Sync")] public AdaptiveSyncLevel adaptiveSynchronization;

            public static AuthoritySettings Default => new()
            {
                ownerAuth = true,
                interpolationTiming = InterpolationTiming.Update,
                adaptiveSynchronization = AdaptiveSyncLevel.Balanced
            };
        }
    }
}
