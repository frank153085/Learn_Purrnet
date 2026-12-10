#if ARENA_SMOKE
using System.Collections.Generic;
using UnityEngine;

namespace LearnPurrnet.Arena.Tests
{
    public sealed class ArenaFlashProbe : MonoBehaviour
    {
        public readonly HashSet<int> played = new HashSet<int>();
        public bool duplicate;
        void ObserveLocalFlash(int sequence) { if (!played.Add(sequence)) duplicate = true; }
    }
}
#endif
