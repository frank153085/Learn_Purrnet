using System;
using System.Collections.Generic;

namespace PurrNet.Pooling
{
    public class HashSetPool<T> : GenericPool<HashSet<T>>
    {
        [ThreadStatic]
        private static HashSetPool<T> _instance;
        private static HashSetPool<T> instance => _instance ??= new HashSetPool<T>();

        static HashSet<T> Factory() => new HashSet<T>();

        static void Reset(HashSet<T> list) => list.Clear();

        public HashSetPool() : base(Factory, Reset)
        {
        }

        public static int GetCount() => instance.count;

        public static HashSet<T> Instantiate()
        {
            return instance.Allocate();
        }

        public static void Destroy(HashSet<T> list) => instance.Delete(list);
    }
}
