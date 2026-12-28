using System;
using UnityEngine;

[assembly: PurrNet.ReflectionRPCTarget(typeof(PurrNet.Tests.ReflectionDispatchProbe))]

namespace PurrNet.Tests
{
    public sealed class ReflectionDispatchProbe : MonoBehaviour
    {
        public int value;
        public int writes;
        public int numbers;
        public int strings;
        public bool fail;
        public bool bypassed;
        public int ReadOnly => value;
        public int this[int index] { get => value; set => this.value = value + index; }

        public int Tracked
        {
            get => fail ? throw new InvalidOperationException("getter failed") : value;
            set
            {
                if (fail) throw new InvalidOperationException("setter failed");
                this.value = value;
                ++writes;
            }
        }

        public void Record(int number)
        {
            bypassed = NetworkReflection.__bypassMethodDispatch;
            numbers += number;
        }

        public void Record(string text)
        {
            bypassed = NetworkReflection.__bypassMethodDispatch;
            strings += text.Length;
        }

        public void Ambiguous(string text) => strings++;
        public void Ambiguous(GameObject obj) => numbers++;
        public void Throw() => throw new InvalidOperationException("nested dispatch");
        public void Mutate(ref int number) => number++;
    }
}
