#if ARENA_DEV || UNITY_EDITOR
using System;
using System.IO;
using PurrNet.Packing;
using PurrNet.Pooling;
using UnityEngine;
using Rockets = PurrNet.Pooling.DisposableList<LearnPurrnet.Arena.RocketState>;

namespace LearnPurrnet.Arena.Tests
{
    // Opt-in paired-build experiment. Preserve exact float bits, including the sign bit.
    internal sealed class RocketRunExperiment
    {
        static DeltaWriteFunc<Rockets> fallbackWrite;
        static DeltaReadFunc<Rockets> fallbackRead;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void Install()
        {
            if (!ArenaBenchRun.Has("-arena-rocket-runs") || fallbackWrite != null) return;
            fallbackWrite = DeltaPacker<Rockets>.WriteFunc;
            fallbackRead = DeltaPacker<Rockets>.ReadFunc;
            var codec = new RocketRunExperiment();
            DeltaPacker<Rockets>.WriteFunc = codec.EncodeRuns;
            DeltaPacker<Rockets>.ReadFunc = codec.DecodeRuns;
        }

        readonly struct Motion
        {
            readonly uint x, y, age;
            public Motion(RocketState a, RocketState b)
            {
                x = Bits(a.position.x) ^ Bits(b.position.x);
                y = Bits(a.position.y) ^ Bits(b.position.y);
                age = Bits(a.age) ^ Bits(b.age);
            }
            public Motion(BitPacker packer) { x=Get(packer); y=Get(packer); age=Get(packer); }
            public bool Same(Motion other) => x == other.x && y == other.y && age == other.age;
            public void Write(BitPacker packer) { Put(x,packer); Put(y,packer); Put(age,packer); }
            public RocketState Apply(RocketState r)
            {
                r.position.x = Float(Bits(r.position.x)^x);
                r.position.y = Float(Bits(r.position.y)^y);
                r.age = Float(Bits(r.age)^age);
                return r;
            }
        }
        static uint Bits(float value) => unchecked((uint)BitConverter.SingleToInt32Bits(value));
        static float Float(uint bits) => BitConverter.Int32BitsToSingle(unchecked((int)bits));
        static void Put(uint value, BitPacker packer) => Packer<PackedUInt>.Write(packer, value);
        static uint Get(BitPacker packer)
        {
            PackedUInt value = default;
            Packer<PackedUInt>.Read(packer, ref value);
            return value.value;
        }
        static bool SameLayout(Rockets a, Rockets b)
        {
            if (a.isDisposed || b.isDisposed || a.Count < 8 || a.Count != b.Count) return false;
            for (int i = 0; i < a.Count; i++)
            {
                var old = a[i]; var next = b[i];
                if (old.owner != next.owner || old.sequence != next.sequence ||
                    Bits(old.direction.x) != Bits(next.direction.x) || Bits(old.direction.y) != Bits(next.direction.y)) return false;
            }
            return true;
        }
        // Instance delegates avoid registering these methods as default PurrNet packers.
        bool EncodeRuns(BitPacker packer, Rockets a, Rockets b)
        {
            bool grouped = SameLayout(a,b);
            packer.WriteBit(grouped);
            if (!grouped) return fallbackWrite(packer,a,b);
            for (int i=0;i<b.Count;)
            {
                var delta = new Motion(a[i],b[i]);
                int next = i+1;
                while (next < b.Count && delta.Same(new Motion(a[next],b[next]))) next++;
                Put((uint)(next-i),packer);
                delta.Write(packer);
                i=next;
            }
            return true;
        }
        void DecodeRuns(BitPacker packer, Rockets a, ref Rockets b)
        {
            if (!packer.ReadBit()) { fallbackRead(packer,a,ref b); return; }
            if (a.isDisposed || a.Count < 8) throw new InvalidDataException("Missing rocket run baseline");
            var result = Rockets.Create(a.Count);
            try
            {
                while (result.Count < a.Count)
                {
                    uint length = Get(packer);
                    if (length == 0 || length > a.Count-result.Count) throw new InvalidDataException("Invalid rocket run length");
                    var delta = new Motion(packer);
                    for (int j=0;j<length;j++) result.Add(delta.Apply(a[result.Count]));
                }
            }
            catch { result.Dispose(); throw; }
            b.Dispose();
            b=result;
        }
    }
}
#endif
