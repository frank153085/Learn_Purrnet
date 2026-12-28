using System;
using System.Runtime.CompilerServices;
using PurrNet.Modules;
using PurrNet.Packing;

namespace PurrNet
{
    public struct UnionRPCHeader : IPackedAuto, IEquatable<UnionRPCHeader>
    {
        public const int MAX_SIZE = 6 + 6 + 6 + MinimalIdentityHeader.MAX_SIZE;

        public MinimalIdentityHeader? identityRpc;
        public MinimalModuleHeader? moduleRpc;
        public MinimalStaticHeader? staticRpc;

        public Size rpcId;
        public PlayerID senderId;
        public PlayerID? targetId;

        public NetworkModuleRPCHeader ToModuleHeader()
        {
            return new NetworkModuleRPCHeader
            {
                childId = moduleRpc!.Value.childId,
                sceneId = identityRpc!.Value.sceneId,
                networkId = identityRpc!.Value.networkId,
                rpcId = rpcId,
                senderId = senderId,
                targetId = targetId
            };
        }

        public NetworkIdentityRPCHeader ToIdentityHeader()
        {
            return new NetworkIdentityRPCHeader
            {
                sceneId = identityRpc!.Value.sceneId,
                networkId = identityRpc!.Value.networkId,
                rpcId = rpcId,
                senderId = senderId,
                targetId = targetId
            };
        }

        public StaticRPCHeader ToStaticHeader()
        {
            return new StaticRPCHeader
            {
                typeHash = staticRpc!.Value.typeHash,
                rpcId = rpcId,
                senderId = senderId,
                targetId = targetId
            };
        }

        public UnionRPCHeader(NetworkIdentityRPCHeader identityRpc)
        {
            this.identityRpc = new MinimalIdentityHeader
            {
                sceneId = identityRpc.sceneId,
                networkId = identityRpc.networkId
            };
            rpcId = identityRpc.rpcId;
            senderId = identityRpc.senderId;
            targetId = identityRpc.targetId;
            moduleRpc = null;
            staticRpc = null;
        }

        public UnionRPCHeader(NetworkModuleRPCHeader moduleRpc)
        {
            this.moduleRpc = new MinimalModuleHeader
            {
                childId = moduleRpc.childId,
            };

            this.identityRpc = new MinimalIdentityHeader
            {
                sceneId = moduleRpc.sceneId,
                networkId = moduleRpc.networkId
            };

            rpcId = moduleRpc.rpcId;
            senderId = moduleRpc.senderId;
            targetId = moduleRpc.targetId;
            staticRpc = null;
        }

        public UnionRPCHeader(StaticRPCHeader staticRpc)
        {
            this.staticRpc = new MinimalStaticHeader
            {
                typeHash = staticRpc.typeHash,
            };
            rpcId = staticRpc.rpcId;
            senderId = staticRpc.senderId;
            targetId = staticRpc.targetId;
            identityRpc = null;
            moduleRpc = null;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool Equals(UnionRPCHeader other)
        {
            if (rpcId.value != other.rpcId.value ||
                senderId.id.value != other.senderId.id.value ||
                senderId.isBot != other.senderId.isBot)
                return false;

            bool hasT = targetId.HasValue;
            if (hasT != other.targetId.HasValue)
                return false;
            if (hasT)
            {
                var a = targetId.GetValueOrDefault();
                var b = other.targetId.GetValueOrDefault();
                if (a.id.value != b.id.value || a.isBot != b.isBot)
                    return false;
            }

            bool hasId = identityRpc.HasValue;
            if (hasId != other.identityRpc.HasValue)
                return false;
            if (hasId)
            {
                var a = identityRpc.GetValueOrDefault();
                var b = other.identityRpc.GetValueOrDefault();
                if (a.networkId.id.value != b.networkId.id.value ||
                    a.networkId.scope.id.value != b.networkId.scope.id.value ||
                    a.networkId.scope.isBot != b.networkId.scope.isBot ||
                    a.sceneId.id.value != b.sceneId.id.value)
                    return false;
            }

            bool hasMod = moduleRpc.HasValue;
            if (hasMod != other.moduleRpc.HasValue)
                return false;
            if (hasMod && moduleRpc.GetValueOrDefault().childId.value != other.moduleRpc.GetValueOrDefault().childId.value)
                return false;

            bool hasStat = staticRpc.HasValue;
            if (hasStat != other.staticRpc.HasValue)
                return false;
            if (hasStat && staticRpc.GetValueOrDefault().typeHash != other.staticRpc.GetValueOrDefault().typeHash)
                return false;

            return true;
        }

        public override bool Equals(object obj)
        {
            return obj is UnionRPCHeader other && Equals(other);
        }

        public override int GetHashCode()
        {
            return HashCode.Combine(identityRpc, moduleRpc, staticRpc);
        }
    }

    public static class UnionRPCHeaderPacking
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static byte GetKind(in UnionRPCHeader h)
        {
            bool hasId = h.identityRpc.HasValue;
            bool hasMod = h.moduleRpc.HasValue;
            bool hasStat = h.staticRpc.HasValue;

            if (hasId && !hasStat)
                return hasMod ? (byte)1 : (byte)0;
            if (hasStat && !hasId && !hasMod)
                return 2;
            return 3;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static bool PlayerExactEquals(PlayerID a, PlayerID b) =>
            a.id.value == b.id.value && a.isBot == b.isBot;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static bool NullablePlayerExactEquals(PlayerID? a, PlayerID? b)
        {
            bool hasA = a.HasValue;
            if (hasA != b.HasValue)
                return false;
            return !hasA || PlayerExactEquals(a.GetValueOrDefault(), b.GetValueOrDefault());
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static void WritePlayerChanged(PlayerID oldVal, PlayerID newVal, BitPacker packer)
        {
            bool botChanged = oldVal.isBot != newVal.isBot;
            if (!botChanged)
            {
                packer.WriteBit(false);
                DeltaPackInteger.WriteDiff64NoFlag(
                    PackingIntegers.ZigzagEncode((long)(newVal.id.value - oldVal.id.value)), packer);
                return;
            }

            bool idChanged = oldVal.id.value != newVal.id.value;
            packer.WriteBits(idChanged ? 3UL : 1UL, 2);
            if (idChanged)
                DeltaPackInteger.WriteDiff64NoFlag(
                    PackingIntegers.ZigzagEncode((long)(newVal.id.value - oldVal.id.value)), packer);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static PlayerID ReadPlayerChanged(PlayerID oldVal, BitPacker packer)
        {
            bool botChanged = packer.ReadBit();
            if (!botChanged)
            {
                long diff = PackingIntegers.ZigzagDecode(DeltaPackInteger.ReadDiff64NoFlag(packer));
                return new PlayerID((ulong)((long)oldVal.id.value + diff), oldVal.isBot);
            }

            bool idChanged = packer.ReadBit();
            ulong newId = oldVal.id.value;
            if (idChanged)
            {
                long diff = PackingIntegers.ZigzagDecode(DeltaPackInteger.ReadDiff64NoFlag(packer));
                newId = (ulong)((long)newId + diff);
            }
            return new PlayerID(newId, !oldVal.isBot);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static void WriteTargetChanged(PlayerID? oldVal, PlayerID? newVal, BitPacker packer)
        {
            if (!oldVal.HasValue)
            {
                // old was null, so new must have a value
                WritePlayerChanged(default, newVal.GetValueOrDefault(), packer);
                return;
            }

            if (!newVal.HasValue)
            {
                packer.WriteBit(false);
                return;
            }

            packer.WriteBit(true);
            WritePlayerChanged(oldVal.GetValueOrDefault(), newVal.GetValueOrDefault(), packer);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static PlayerID? ReadTargetChanged(PlayerID? oldVal, BitPacker packer)
        {
            if (!oldVal.HasValue)
                return ReadPlayerChanged(default, packer);

            if (!packer.ReadBit())
                return null;

            return ReadPlayerChanged(oldVal.GetValueOrDefault(), packer);
        }

        [UsedByIL]
        public static bool WriteDelta(BitPacker packer, UnionRPCHeader oldvalue, UnionRPCHeader newvalue)
        {
            byte kind = GetKind(newvalue);
            if (kind == 3)
            {
                if (oldvalue.Equals(newvalue))
                {
                    packer.WriteBit(false);
                    return false;
                }
                WriteFallback(newvalue, packer);
                return true;
            }

            // Compact masks cover every field, including the bot flag and a nullable
            // target. A zero mask only means unchanged when the layout is identical.
            bool kindChanged = kind != GetKind(oldvalue);
            return kind == 2
                ? WriteStatic(packer, oldvalue, newvalue, kindChanged)
                : WriteIdentity(packer, oldvalue, newvalue, kind, kindChanged);
        }

        // Every compact header includes this three-bit group. The kind-specific
        // address fields precede it; the optional module id always follows it.
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static ulong CallMask(in UnionRPCHeader previous, in UnionRPCHeader next)
        {
            ulong mask = 0;
            if (previous.rpcId.value != next.rpcId.value) mask |= 1UL;
            if (!PlayerExactEquals(previous.senderId, next.senderId)) mask |= 2UL;
            if (!NullablePlayerExactEquals(previous.targetId, next.targetId)) mask |= 4UL;
            return mask;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static void WriteCall(BitPacker packer, in UnionRPCHeader previous, in UnionRPCHeader next, ulong mask)
        {
            if ((mask & 1UL) != 0)
                DeltaPackInteger.WriteDiff32NoFlag(
                    PackingIntegers.ZigzagEncode((int)(next.rpcId.value - previous.rpcId.value)), packer);
            if ((mask & 2UL) != 0)
                WritePlayerChanged(previous.senderId, next.senderId, packer);
            if ((mask & 4UL) != 0)
                WriteTargetChanged(previous.targetId, next.targetId, packer);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static bool WriteIdentity(BitPacker packer, in UnionRPCHeader previous, in UnionRPCHeader next,
            byte kind, bool kindChanged)
        {
            var from = previous.identityRpc.GetValueOrDefault();
            var to = next.identityRpc.GetValueOrDefault();
            ulong mask = CallMask(previous, next) << 3;
            if (from.networkId.id.value != to.networkId.id.value) mask |= 1UL;
            if (!PlayerExactEquals(from.networkId.scope, to.networkId.scope)) mask |= 2UL;
            if (from.sceneId.id.value != to.sceneId.id.value) mask |= 4UL;
            uint child = next.moduleRpc.GetValueOrDefault().childId.value;
            uint oldChild = previous.moduleRpc.GetValueOrDefault().childId.value;
            if (kind == 1 && child != oldChild) mask |= 64UL;
            if (mask == 0 && !kindChanged)
            {
                packer.WriteBit(false);
                return false;
            }

            if (kindChanged)
                packer.WriteBits(3UL | ((ulong)kind << 2) | (mask << 4), (byte)(10 + kind));
            else
                packer.WriteBits(1UL | (mask << 2), (byte)(8 + kind));

            if ((mask & 1UL) != 0)
                DeltaPackInteger.WriteDiff64NoFlag(
                    PackingIntegers.ZigzagEncode((long)(to.networkId.id.value - from.networkId.id.value)), packer);
            if ((mask & 2UL) != 0)
                WritePlayerChanged(from.networkId.scope, to.networkId.scope, packer);
            if ((mask & 4UL) != 0)
                DeltaPackInteger.WriteDiff32NoFlag(
                    PackingIntegers.ZigzagEncode((int)(to.sceneId.id.value - from.sceneId.id.value)), packer);
            WriteCall(packer, previous, next, mask >> 3);
            if ((mask & 64UL) != 0)
                DeltaPackInteger.WriteDiff32NoFlag(PackingIntegers.ZigzagEncode((int)(child - oldChild)), packer);
            return true;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static bool WriteStatic(BitPacker packer, in UnionRPCHeader previous, in UnionRPCHeader next,
            bool kindChanged)
        {
            uint from = previous.staticRpc.GetValueOrDefault().typeHash;
            uint to = next.staticRpc.GetValueOrDefault().typeHash;
            ulong mask = CallMask(previous, next) << 1;
            if (from != to) mask |= 1UL;
            if (mask == 0 && !kindChanged)
            {
                packer.WriteBit(false);
                return false;
            }
            if (kindChanged)
                packer.WriteBits(3UL | (2UL << 2) | (mask << 4), 8);
            else
                packer.WriteBits(1UL | (mask << 2), 6);

            if ((mask & 1UL) != 0)
                DeltaPackInteger.WriteDiff32NoFlag(PackingIntegers.ZigzagEncode((int)(to - from)), packer);
            WriteCall(packer, previous, next, mask >> 1);
            return true;
        }

        // Keep the stream last on two- and three-parameter helpers. Stream-first
        // signatures with ref parameters are treated as global codecs by the weaver.
        private static void WriteFallback(in UnionRPCHeader newvalue, BitPacker packer)
        {
            // Fallback (kind == 3): arbitrary/empty nullable combination
            ulong presence = (newvalue.identityRpc.HasValue ? 1UL : 0UL) |
                             (newvalue.moduleRpc.HasValue ? 2UL : 0UL) |
                             (newvalue.staticRpc.HasValue ? 4UL : 0UL);
            packer.WriteBits(3UL | (3UL << 2) | (presence << 4), 7);
            if (newvalue.identityRpc.HasValue)
                Packer<MinimalIdentityHeader>.Write(packer, newvalue.identityRpc.Value);
            if (newvalue.moduleRpc.HasValue)
                Packer<MinimalModuleHeader>.Write(packer, newvalue.moduleRpc.Value);
            if (newvalue.staticRpc.HasValue)
                Packer<MinimalStaticHeader>.Write(packer, newvalue.staticRpc.Value);
            Packer<Size>.Write(packer, newvalue.rpcId);
            Packer<PlayerID>.Write(packer, newvalue.senderId);
            Packer<PlayerID?>.Write(packer, newvalue.targetId);
        }

        [UsedByIL]
        public static void ReadDelta(BitPacker packer, UnionRPCHeader oldvalue, ref UnionRPCHeader value)
        {
            if (!TryReadMask(packer, oldvalue, out byte kind, out uint mask))
            {
                value = oldvalue;
                return;
            }

            if (kind == 3)
            {
                ReadFallback(mask, ref value, packer);
                return;
            }

            // Commit only after every field is available, including the child id.
            var decoded = oldvalue;
            if (kind == 2)
            {
                uint hash = oldvalue.staticRpc.GetValueOrDefault().typeHash;
                if ((mask & 1u) != 0)
                    hash = ReadUIntDiff(packer, hash);
                decoded.identityRpc = null;
                decoded.moduleRpc = null;
                decoded.staticRpc = new MinimalStaticHeader { typeHash = hash };
                ReadCall(mask >> 1, ref decoded, packer);
            }
            else
            {
                decoded.staticRpc = null;
                decoded.identityRpc = ReadIdentity(packer, mask, oldvalue.identityRpc.GetValueOrDefault());
                ReadCall(mask >> 3, ref decoded, packer);
                decoded.moduleRpc = null;
                if (kind == 1)
                {
                    uint child = oldvalue.moduleRpc.GetValueOrDefault().childId.value;
                    if ((mask & 64u) != 0)
                        child = ReadUIntDiff(packer, child);
                    decoded.moduleRpc = new MinimalModuleHeader { childId = new Size(child) };
                }
            }
            value = decoded;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static bool TryReadMask(BitPacker packer, in UnionRPCHeader previous, out byte kind, out uint mask)
        {
            kind = 0;
            mask = 0;
            if (packer.HasReadableBits(11))
            {
                ulong word = packer.PeekBitsWithoutChecks(11);
                if ((word & 1UL) == 0)
                {
                    packer.SkipBitsWithoutChecks(1);
                    return false;
                }

                bool changed = (word & 2UL) != 0;
                kind = changed ? (byte)((word >> 2) & 3UL) : GetKind(previous);
                int shift = changed || kind == 3 ? 4 : 2;
                int width = MaskWidth(kind);
                mask = (uint)((word >> shift) & ((1UL << width) - 1));
                packer.SkipBitsWithoutChecks(shift + width);
                return true;
            }

            if (!packer.ReadBit())
                return false;
            kind = packer.ReadBit() ? (byte)packer.ReadBits(2) : GetKind(previous);
            mask = (uint)packer.ReadBits(MaskWidth(kind));
            return true;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static byte MaskWidth(byte kind) => kind switch { 0 => 6, 1 => 7, 2 => 4, _ => 3 };

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static uint ReadUIntDiff(BitPacker packer, uint previous) =>
            (uint)(previous + PackingIntegers.ZigzagDecode((uint)DeltaPackInteger.ReadDiff32NoFlag(packer)));

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static MinimalIdentityHeader ReadIdentity(BitPacker packer, uint mask, MinimalIdentityHeader from)
        {
            ulong id = from.networkId.id.value;
            if ((mask & 1u) != 0)
            {
                long diff = PackingIntegers.ZigzagDecode(DeltaPackInteger.ReadDiff64NoFlag(packer));
                id = (ulong)((long)id + diff);
            }
            var scope = from.networkId.scope;
            if ((mask & 2u) != 0)
                scope = ReadPlayerChanged(scope, packer);
            uint scene = from.sceneId.id.value;
            if ((mask & 4u) != 0)
                scene = ReadUIntDiff(packer, scene);
            return new MinimalIdentityHeader { networkId = new NetworkID(id, scope), sceneId = new SceneID((ushort)scene) };
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static void ReadCall(uint mask, ref UnionRPCHeader header, BitPacker packer)
        {
            if ((mask & 1u) != 0)
                header.rpcId = new Size(ReadUIntDiff(packer, header.rpcId.value));
            if ((mask & 2u) != 0)
                header.senderId = ReadPlayerChanged(header.senderId, packer);
            if ((mask & 4u) != 0)
                header.targetId = ReadTargetChanged(header.targetId, packer);
        }

        private static void ReadFallback(uint mask, ref UnionRPCHeader value, BitPacker packer)
        {
            // Fallback (kind == 3)
            MinimalIdentityHeader? fbId = null;
            MinimalModuleHeader? fbMod = null;
            MinimalStaticHeader? fbStat = null;
            if ((mask & 1u) != 0)
            {
                var tmp = default(MinimalIdentityHeader);
                Packer<MinimalIdentityHeader>.Read(packer, ref tmp);
                fbId = tmp;
            }
            if ((mask & 2u) != 0)
            {
                var tmp = default(MinimalModuleHeader);
                Packer<MinimalModuleHeader>.Read(packer, ref tmp);
                fbMod = tmp;
            }
            if ((mask & 4u) != 0)
            {
                var tmp = default(MinimalStaticHeader);
                Packer<MinimalStaticHeader>.Read(packer, ref tmp);
                fbStat = tmp;
            }
            Size fbRpcId = default;
            PlayerID fbSender = default;
            PlayerID? fbTarget = default;
            Packer<Size>.Read(packer, ref fbRpcId);
            Packer<PlayerID>.Read(packer, ref fbSender);
            Packer<PlayerID?>.Read(packer, ref fbTarget);
            value = new UnionRPCHeader
            {
                identityRpc = fbId,
                moduleRpc = fbMod,
                staticRpc = fbStat,
                rpcId = fbRpcId,
                senderId = fbSender,
                targetId = fbTarget
            };
        }
    }
}
