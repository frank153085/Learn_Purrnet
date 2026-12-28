using System;
using System.Collections.Generic;

namespace PurrNet.Pooling
{
    public class DictionaryPool<TKey, TValue> : GenericPool<Dictionary<TKey, TValue>>
    {
        [ThreadStatic]
        private static DictionaryPool<TKey, TValue> _instance;
        private static DictionaryPool<TKey, TValue> instance => _instance ??= new DictionaryPool<TKey, TValue>();

        static Dictionary<TKey, TValue> Factory() => new ();

        static void Reset(Dictionary<TKey, TValue> dic) => dic.Clear();

        private DictionaryPool() : base(Factory, Reset) { }

        public static Dictionary<TKey, TValue> Instantiate()
        {
            var allocated = instance.Allocate();
#if UNITY_EDITOR && PURR_LEAKS_CHECK
            AllocationTracker.Track(allocated);
#endif
            return allocated;
        }

        public static void Destroy(Dictionary<TKey, TValue> list)
        {
#if UNITY_EDITOR && PURR_LEAKS_CHECK
            AllocationTracker.UnTrack(list);
#endif
            instance.Delete(list);
        }
    }
}
