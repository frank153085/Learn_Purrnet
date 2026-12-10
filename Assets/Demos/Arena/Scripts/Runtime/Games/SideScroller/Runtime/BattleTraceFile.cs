#if UNITY_EDITOR || ARENA_DEV
using System;
using System.Globalization;
using System.IO;
using System.Text;
using PurrNet.Packing;
using UnityEngine;

namespace LearnPurrnet.Arena
{
    [Serializable]
    sealed class BattleTraceFile
    {
        public int schema = 1, room, generation;
        public string build, unity, map, geometry, rules;
        public TraceTick[] frames;
        public PredictionSample[] clients;
        public long timerFrequency;

        public static string Option(string name)
        {
            var args = Environment.GetCommandLineArgs();
            int index = Array.IndexOf(args, name);
            return index >= 0 && index + 1 < args.Length ? args[index + 1] : null;
        }

        public static BattleTraceFile Header(ArenaMap map)
        {
            var layout = new StringBuilder();
            void Add(Vector3 value) => layout.Append(value.ToString("R", CultureInfo.InvariantCulture)).Append('|');
            foreach (var anchor in map.spawns) Add(anchor.position);
            if (map.patrols != null) foreach (var anchor in map.patrols) if (anchor) Add(anchor.position);
            foreach (var box in map.cover) { Add(box.bounds.center); Add(box.bounds.size); }
            if (map.exit) { Add(map.exit.bounds.center); Add(map.exit.bounds.size); }
            return new BattleTraceFile { build = Application.version + "/" + Application.buildGUID,
                unity = Application.unityVersion, map = map.gameObject.scene.path,
                geometry = Hash128.Compute(layout.ToString()).ToString(),
                rules = Hash128.Compute(JsonUtility.ToJson(map.rules)).ToString(),
                timerFrequency = System.Diagnostics.Stopwatch.Frequency };
        }

        public string Write()
        {
            string folder = Option("-arena-trace-dir") ?? Path.Combine(Application.persistentDataPath, "ArenaTraces");
            Directory.CreateDirectory(folder);
            string name = $"room-{room}-g{generation}-{DateTime.UtcNow:yyyyMMdd-HHmmssfff}.json";
            string path = Path.Combine(folder, name);
            File.WriteAllText(path + ".tmp", JsonUtility.ToJson(this, true));
            File.Move(path + ".tmp", path);
            return path;
        }
    }

    [Serializable]
    sealed class TraceTick
    {
        public ulong tick;
        public int gameTick, firstSequence, secondSequence, enemyBytes, rocketBytes, effectBytes;
        public int enemyCount, rocketCount, effectCount;
        public long duplicateTimerTicks;
        public float delta, hit0, hit1;
        public string checkpoint, inputs, initialPoses, key, events, phase;
        public Vector2 firstPosition, secondPosition;
        public bool paused, gate;
    }

    static class TracePacking
    {
        public static string Encode<T>(T value)
        {
            using var pack = BitPackerPool.Get();
            Packer<T>.Write(pack, value);
            var segment = pack.AsSegment();
            return Convert.ToBase64String(segment.Array, segment.Offset, segment.Count);
        }

        public static string Pair<T>(T a, T b)
        {
            using var pack = BitPackerPool.Get();
            Packer<T>.Write(pack, a);
            Packer<T>.Write(pack, b);
            var segment = pack.AsSegment();
            return Convert.ToBase64String(segment.Array, segment.Offset, segment.Count);
        }

        public static void ReadPair<T>(string data, T[] destination)
        {
            using var pack = BitPackerPool.Get(Convert.FromBase64String(data));
            Packer<T>.Read(pack, ref destination[0]);
            Packer<T>.Read(pack, ref destination[1]);
        }

        public static int Bytes<T>(T value)
        {
            using var pack = BitPackerPool.Get();
            Packer<T>.Write(pack, value);
            return pack.positionInBytes;
        }

        public static string Key(MatchState state, BattleFrame frame)
        {
            using var pack = BitPackerPool.Get();
            Packer<MatchState>.Write(pack, state);
            foreach (var pose in frame.motion) Packer<FighterMotion>.Write(pack, pose);
            return pack.GetDeterministicHash64().ToString("x16");
        }
    }
}
#endif
