using PurrNet.Modules;
using PurrNet.Pooling;
using UnityEngine;

namespace PurrNet
{
    [DontPack]
    internal struct NetworkBoneRig
    {
        private DisposableList<Transform> _bones;
        private BoneInfo[] _bonesInfo;
        private Interpolated<Vector3>[] _positions;
        private Interpolated<Quaternion>[] _rotations;
        private Interpolated<Vector3>[] _scales;

        public static NetworkBoneRig Create() => new() { _bones = DisposableList<Transform>.Create(512) };
        public void Dispose() => _bones.Dispose();

        public void Clear()
        {
            _bones.Clear();
            _bonesInfo = null;
            _positions = null;
            _rotations = null;
            _scales = null;
        }

        public int count => _bones.Count;
        public bool initialized => _bonesInfo != null;
        public ref readonly BoneInfo this[uint index] => ref _bonesInfo[index];

        public void Rebuild(NetworkBones owner, float sendDelta, int minBuffer, int maxBuffer)
        {
            using var renderers = DisposableList<SkinnedMeshRenderer>.Create(32);

            owner.gameObject.GetComponentsInChildren<SkinnedMeshRenderer>(true, renderers.list);
            _bones.Clear();

            for (var rIdx = 0; rIdx < renderers.list.Count; rIdx++)
            {
                var r = renderers.list[rIdx];
                var bones = r.bones;

                for (int bIdx = 0; bIdx < bones.Length; bIdx++)
                {
                    if (bones[bIdx] && !_bones.Contains(bones[bIdx]))
                        _bones.Add(bones[bIdx]);
                }
            }

            var extraBones = owner.extraBones;
            if (extraBones != null)
            {
                for (var bIdx = 0; bIdx < extraBones.Length; bIdx++)
                {
                    var bone = extraBones[bIdx];

                    if (!bone)
                        continue;

                    if (!_bones.Contains(bone))
                        _bones.Add(bone);
                }
            }

            _positions = new Interpolated<Vector3>[_bones.Count];
            _rotations = new Interpolated<Quaternion>[_bones.Count];
            _scales = new Interpolated<Vector3>[_bones.Count];
            _bonesInfo = new BoneInfo[_bones.Count];

            var nid = owner.id!.Value;
            var sceneId = owner.sceneId;

            for (var bIdx = 0; bIdx < _bones.Count; bIdx++)
            {
                var posId = new NetworkBoneID(sceneId, nid, bIdx, BoneInfoType.Position);
                var rotId = new NetworkBoneID(sceneId, nid, bIdx, BoneInfoType.Rotation);
                var scaleId = new NetworkBoneID(sceneId, nid, bIdx, BoneInfoType.Scale);
                _bonesInfo[bIdx] = new BoneInfo
                {
                    posHash = posId,
                    rotHash = rotId,
                    scaleHash = scaleId,
                    posKeyHash = DeltaModule.GetKeyHash(posId),
                    rotKeyHash = DeltaModule.GetKeyHash(rotId),
                    scaleKeyHash = DeltaModule.GetKeyHash(scaleId),
                };
                _positions[bIdx] = new Interpolated<Vector3>(
                    Vector3.Lerp, sendDelta, _bones[bIdx].localPosition, maxBuffer, minBuffer);
                _rotations[bIdx] = new Interpolated<Quaternion>(
                    Quaternion.Slerp, sendDelta, _bones[bIdx].localRotation, maxBuffer, minBuffer);
                _scales[bIdx] = new Interpolated<Vector3>(
                    Vector3.Lerp, sendDelta, _bones[bIdx].localScale, maxBuffer, minBuffer);
            }

            Capture();
        }

        public void Capture()
        {
            for (var i = 0; i < _bones.Count; i++)
            {
                var bone = _bones[i];
                // Never renumber the following bones if a transform disappears mid-session.
                if (!bone) continue;
                ref var boneInfo = ref _bonesInfo[i];
                boneInfo.localScale = bone.localScale;
                bone.GetLocalPositionAndRotation(out boneInfo.localPosition, out boneInfo.localRotation);
            }
        }

        public void Teleport()
        {
            for (var bIdx = 0; bIdx < _bones.Count; bIdx++)
            {
                if (!_bones[bIdx]) continue;
                _positions[bIdx].Teleport(_bones[bIdx].localPosition);
                _rotations[bIdx].Teleport(_bones[bIdx].localRotation);
                _scales[bIdx].Teleport(_bones[bIdx].localScale);
            }
        }

        public void AddPosition(uint index, Vector3 value) => _positions[index].Add(value);
        public void AddRotation(uint index, Quaternion value) => _rotations[index].Add(value);
        public void AddScale(uint index, Vector3 value) => _scales[index].Add(value);

        public void Advance(float dt)
        {
            for (var i = 0; i < _bones.Count; i++)
            {
                var bone = _bones[i];
                if (!bone) continue;
                ref var boneInfo = ref _bonesInfo[i];

                var locPos = _positions[i].Advance(dt);
                var locRot = _rotations[i].Advance(dt);
                var locScale = _scales[i].Advance(dt);

                bone.SetLocalPositionAndRotation(locPos, locRot);
                bone.localScale = locScale;

                boneInfo.localPosition = locPos;
                boneInfo.localRotation = locRot;
                boneInfo.localScale = locScale;
            }
        }
    }
}
