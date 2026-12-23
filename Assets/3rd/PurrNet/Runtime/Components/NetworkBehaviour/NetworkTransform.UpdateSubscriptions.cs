using System;
using PurrNet.Utils;

namespace PurrNet
{
    public sealed partial class NetworkTransform
    {
        // Cache the delegates once in Awake. Pooling only changes the subscriptions.
        [DontPack]
        private struct UpdateSubscriptions
        {
            private readonly Action _onFrame;
            private PurrAction<Action> _frames;
            private int _frameHandle;
#if UNITY_PHYSICS_3D || UNITY_PHYSICS_2D
            private readonly Action _onLateFixed;
            private int _fixedHandle;
#endif

            public UpdateSubscriptions(NetworkTransform owner)
            {
                _onFrame = owner.OnFrameUpdate;
                _frames = null;
                _frameHandle = PurrAction<Action>.InvalidHandle;
#if UNITY_PHYSICS_3D || UNITY_PHYSICS_2D
                _onLateFixed = owner.LateFixedUpdate;
                _fixedHandle = PurrAction<Action>.InvalidHandle;
#endif
            }

            public void Enable(NetworkTransform owner)
            {
                RegisterFrame(owner._authority.interpolationTiming);
#if UNITY_PHYSICS_3D || UNITY_PHYSICS_2D
                if (owner._observerPose.hasBody)
                    _fixedHandle = UnityLatestUpdate.fixedUpdate.Add(_onLateFixed);
#endif
            }

            public void Disable()
            {
                UnregisterFrame();
#if UNITY_PHYSICS_3D || UNITY_PHYSICS_2D
                if (_fixedHandle != PurrAction<Action>.InvalidHandle)
                    UnityLatestUpdate.fixedUpdate.RemoveAt(_fixedHandle, _onLateFixed);
                _fixedHandle = PurrAction<Action>.InvalidHandle;
#endif
            }

#if UNITY_EDITOR
            // An inspector edit must leave disabled objects and the physics callback alone.
            public void RefreshFrame(InterpolationTiming timing)
            {
                if (_frames == null)
                    return;

                UnregisterFrame();
                RegisterFrame(timing);
            }
#endif

            private void RegisterFrame(InterpolationTiming timing)
            {
                _frames = timing switch
                {
                    InterpolationTiming.LateUpdate => UnityUpdate.lateUpdate,
                    InterpolationTiming.LateLateUpdate => UnityLatestUpdate.latestUpdate,
                    _ => UnityUpdate.update
                };
                _frameHandle = _frames.Add(_onFrame);
            }

            private void UnregisterFrame()
            {
                _frames?.RemoveAt(_frameHandle, _onFrame);
                _frames = null;
                _frameHandle = PurrAction<Action>.InvalidHandle;
            }
        }
    }
}
