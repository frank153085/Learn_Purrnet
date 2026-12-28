using PurrNet.Modules;
using PurrNet.Packing;
using PurrNet.Utils;
using Unity.Mathematics;
using UnityEngine;

namespace PurrNet
{
    // Transform payloads only. Packet framing and baseline selection belong to the stream.
    internal static class NetworkTransformCodec
    {
        internal static bool CanDeltaAgainst(this NetworkTransform nt, in NetworkTransformState baseline)
        {
            return baseline.data.absolutePosition.HasValue == nt.capturedState.data.absolutePosition.HasValue;
        }

        internal static void WriteAbsoluteState(this NetworkTransform nt, BitPacker packer)
        {
            var state = nt.capturedState;

            if (nt.usesNetworkFrame)
            {
                packer.WriteBits((ulong)state.frame, 2);
                if (state.frame == NetworkTransformFrame.LocalIdentity)
                    Packer<NetworkID>.Write(packer, state.parentId);
            }

            if (nt.syncPosition)
            {
                bool isAbsolute = state.data.absolutePosition.HasValue;
                packer.WriteBits(isAbsolute ? 1UL : 0UL, 1);

                if (isAbsolute)
                    Packer<double3>.Write(packer, state.data.absolutePosition.Value);
                else
                    Packer<CompressedVector3>.Write(packer, state.data.position.GetValueOrDefault());
            }

            if (nt.syncRotation)
                Packer<PackedQuaternion>.Write(packer, state.data.rotation);

            if (nt.syncScale)
                Packer<CompressedVector3>.Write(packer, state.data.scale);
        }

        internal static NetworkTransformState ReadAbsoluteState(this NetworkTransform nt, BitPacker packer)
        {
            var state = default(NetworkTransformState);

            if (nt.usesNetworkFrame)
            {
                state.frame = (NetworkTransformFrame)packer.ReadBits(2);
                if (state.frame == NetworkTransformFrame.LocalIdentity)
                    Packer<NetworkID>.Read(packer, ref state.parentId);
            }
            else
            {
                state.frame = NetworkTransformFrame.World;
            }

            if (nt.syncPosition)
            {
                bool isAbsolute = packer.ReadBits(1) == 1;
                if (isAbsolute)
                {
                    double3 pos = default;
                    Packer<double3>.Read(packer, ref pos);
                    state.data.absolutePosition = pos;
                }
                else
                {
                    CompressedVector3 pos = default;
                    Packer<CompressedVector3>.Read(packer, ref pos);
                    state.data.position = pos;
                }
            }
            else
            {
                state.data.position = default(CompressedVector3);
            }

            if (nt.syncRotation)
                Packer<PackedQuaternion>.Read(packer, ref state.data.rotation);
            else
                state.data.rotation = Quaternion.identity;

            if (nt.syncScale)
                Packer<CompressedVector3>.Read(packer, ref state.data.scale);

            return state;
        }

        // Prediction residuals are mostly a few hundred millimetres: Exp-Golomb grows one bit per
        // doubling instead of a byte per seven bits.
        private const int RESIDUAL_GOLOMB_K = 5;

        // A static (BitPacker, int) writer is auto-registered globally by the weaver.
        private static void WriteResidual(int residual, BitPacker packer)
        {
            if (residual == 0)
            {
                packer.WriteBit(false);
                return;
            }

            packer.WriteBit(true);
            long r = residual;
            ulong x = (ulong)((r << 1) ^ (r >> 63)) - 1 + (1UL << RESIDUAL_GOLOMB_K);
            int high = 63 - PackingIntegers.CountLeadingZeroBits(x);
            int q = high - RESIDUAL_GOLOMB_K;
            for (int i = 0; i < q; i++)
                packer.WriteBit(false);
            packer.WriteBit(true);
            packer.WriteBits(x & ((1UL << high) - 1), (byte)high);
        }

        internal static int ReadResidual(BitPacker packer)
        {
            if (!packer.ReadBit())
                return 0;

            int q = 0;
            while (!packer.ReadBit())
            {
                if (++q > 40)
                    throw new System.OverflowException("Position residual too long");
            }

            int high = q + RESIDUAL_GOLOMB_K;
            ulong x = (1UL << high) | packer.ReadBits((byte)high);
            ulong z = x - (1UL << RESIDUAL_GOLOMB_K) + 1;
            long r = (long)(z >> 1) ^ -(long)(z & 1);
            return (int)r;
        }

        private static void WritePositionResidual(BitPacker packer, in CompressedVector3 predicted, in CompressedVector3 value)
        {
            WriteResidual(value.x.rounded - predicted.x.rounded, packer);
            WriteResidual(value.y.rounded - predicted.y.rounded, packer);
            WriteResidual(value.z.rounded - predicted.z.rounded, packer);
        }

        private static CompressedVector3 ReadPositionResidual(BitPacker packer, in CompressedVector3 predicted)
        {
            int x = predicted.x.rounded + ReadResidual(packer);
            int y = predicted.y.rounded + ReadResidual(packer);
            int z = predicted.z.rounded + ReadResidual(packer);
            return new CompressedVector3(new CompressedFloat(x), new CompressedFloat(y), new CompressedFloat(z));
        }

        internal static void WriteDeltaState(this NetworkTransform nt, BitPacker packer, in NetworkTransformState baseline, in NetworkTransformState predicted)
        {
            var state = nt.capturedState;

            if (nt.usesNetworkFrame)
            {
                bool sameFrame = state.frame == baseline.frame && state.parentId.Equals(baseline.parentId);
                packer.WriteBits(sameFrame ? 1UL : 0UL, 1);
                if (!sameFrame)
                {
                    packer.WriteBits((ulong)state.frame, 2);
                    if (state.frame == NetworkTransformFrame.LocalIdentity)
                        DeltaPacker<NetworkID>.Write(packer, baseline.parentId, state.parentId);
                }
            }

            if (nt.syncPosition)
                WritePositionDelta(packer, state.data, baseline.data, predicted.data);

            if (nt.syncRotation)
            {
                bool changed = !state.data.rotation.Equals(baseline.data.rotation);
                packer.WriteBits(changed ? 1UL : 0UL, 1);
                if (changed)
                    DeltaPacker<PackedQuaternion>.Write(packer, predicted.data.rotation, state.data.rotation);
            }

            if (nt.syncScale)
            {
                bool changed = !state.data.scale.Equals(baseline.data.scale);
                packer.WriteBits(changed ? 1UL : 0UL, 1);
                if (changed)
                    DeltaPacker<CompressedVector3>.Write(packer, predicted.data.scale, state.data.scale);
            }
        }

        internal static NetworkTransformState ReadDeltaState(this NetworkTransform nt, BitPacker packer, in NetworkTransformState baseline, in NetworkTransformState predicted)
        {
            var state = default(NetworkTransformState);

            if (nt.usesNetworkFrame)
            {
                bool sameFrame = packer.ReadBits(1) == 1;
                if (sameFrame)
                {
                    state.frame = baseline.frame;
                    state.parentId = baseline.parentId;
                }
                else
                {
                    state.frame = (NetworkTransformFrame)packer.ReadBits(2);
                    if (state.frame == NetworkTransformFrame.LocalIdentity)
                    {
                        state.parentId = baseline.parentId;
                        DeltaPacker<NetworkID>.Read(packer, baseline.parentId, ref state.parentId);
                    }
                }
            }
            else
            {
                state.frame = NetworkTransformFrame.World;
            }

            state.data = baseline.data;

            if (nt.syncPosition && packer.ReadBits(1) == 1)
            {
                if (baseline.data.absolutePosition.HasValue)
                {
                    var oldPos = baseline.data.absolutePosition.Value;
                    var newPos = oldPos;
                    DeltaPacker<double3>.Read(packer, oldPos, ref newPos);
                    state.data.absolutePosition = newPos;
                }
                else
                {
                    state.data.position = ReadPositionResidual(packer, predicted.data.position.GetValueOrDefault());
                }
            }

            if (nt.syncRotation && packer.ReadBits(1) == 1)
            {
                state.data.rotation = predicted.data.rotation;
                DeltaPacker<PackedQuaternion>.Read(packer, predicted.data.rotation, ref state.data.rotation);
            }

            if (nt.syncScale && packer.ReadBits(1) == 1)
            {
                var refScale = predicted.data.scale;
                var newScale = refScale;
                DeltaPacker<CompressedVector3>.Read(packer, refScale, ref newScale);
                state.data.scale = newScale;
            }

            return state;
        }

        private static void WritePositionDelta(BitPacker packer, in NetworkTransformData state,
            in NetworkTransformData baseline, in NetworkTransformData predicted)
        {
            if (state.absolutePosition.HasValue)
            {
                var oldPos = baseline.absolutePosition.GetValueOrDefault();
                var newPos = state.absolutePosition.GetValueOrDefault();
                bool changed = !oldPos.Equals(newPos);
                packer.WriteBits(changed ? 1UL : 0UL, 1);
                if (changed)
                    DeltaPacker<double3>.Write(packer, oldPos, newPos);
            }
            else
            {
                var newPos = state.position.GetValueOrDefault();
                bool changed = !baseline.position.GetValueOrDefault().Equals(newPos);
                packer.WriteBits(changed ? 1UL : 0UL, 1);
                if (changed)
                    WritePositionResidual(packer, predicted.position.GetValueOrDefault(), newPos);
            }
        }
    }
}
