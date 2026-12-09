#if ARENA_DEV || UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using PurrNet;
using PurrNet.Transports;
using UnityEngine;

namespace LearnPurrnet.Arena.Tests
{
    // Enabled only by the benchmark launcher. Counts transport payload, including all arena/network messages.
    public sealed class ArenaLoadMetrics : MonoBehaviour
    {
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void Install()
        {
            var args = Environment.GetCommandLineArgs();
            int at = Array.IndexOf(args, "-arena-metrics");
            if (at < 0 || at + 1 >= args.Length)
                return;
            var net = FindFirstObjectByType<NetworkManager>();
            var metrics = net.gameObject.AddComponent<ArenaLoadMetrics>();
            metrics.folder = args[at + 1];
            metrics.net = net;
        }
        string folder;
        NetworkManager net;
        bool bound, active, finished;
        double started, nextPoll;
        long tickStart;
        readonly List<double> ticks = new List<double>(4096);
        readonly Dictionary<Connection, long> sent = new Dictionary<Connection, long>(),
                                              received = new Dictionary<Connection, long>();
        void Update()
        {
            if (finished || !net || !net.isServer)
                return;
            if (!bound)
            {
                net.onPreTick += Pre;
                net.tickModule.onReliablePostTick += Post;
                net.currentTransport.onDataSent += Sent;
                net.currentTransport.onDataReceived += Received;
                bound = true;
                File.WriteAllLines(Path.Combine(folder, "hardware.txt"), new[] {
                    SystemInfo.processorType,
                    $"{SystemInfo.processorCount} logical processors; {SystemInfo.systemMemorySize} MiB system RAM",
                    SystemInfo.operatingSystem, "Unity " + Application.unityVersion
                });
                File.WriteAllText(Path.Combine(folder, "listening"), "ok");
            }
            double now = Time.realtimeSinceStartupAsDouble;
            if (!active && now >= nextPoll)
            {
                nextPoll = now + .1;
                if (!File.Exists(Path.Combine(folder, "sample")))
                    return;
                active = true;
                started = now;
            }
            if (!active)
                return;
            if (now - started < 120)
                return;
            active = false;
            finished = true;
            ticks.Sort();
            var seconds = now - started;
            var peers = sent.Keys.Union(received.Keys).OrderBy(p => p.ToString()).ToArray();
            var lines = new List<string> { "seconds,ticks,hz,p99_ms,peers" };
            lines.Add(FormattableString.Invariant(
                $"{seconds:F3},{ticks.Count},{ticks.Count/seconds:F3},{ticks[(int)Math.Ceiling(.99*ticks.Count)-1]:F4},{peers.Length}"));
            File.WriteAllLines(Path.Combine(folder, "server.csv"), lines);
            lines.Clear();
            lines.Add("connection,client_rx_bytes_per_sec,client_tx_bytes_per_sec");
            foreach (var p in peers)
            {
                sent.TryGetValue(p, out long down);
                received.TryGetValue(p, out long up);
                lines.Add(FormattableString.Invariant($"{p},{down/seconds:F1},{up/seconds:F1}"));
            }
            File.WriteAllLines(Path.Combine(folder, "traffic.csv"), lines);
            File.WriteAllText(Path.Combine(folder, "done"), "ok");
        }
        void Pre(bool server)
        {
            if (active && server)
                tickStart = Stopwatch.GetTimestamp();
        }
        void Post()
        {
            if (active && tickStart != 0)
            {
                ticks.Add((Stopwatch.GetTimestamp() - tickStart) * 1000d / Stopwatch.Frequency);
                tickStart = 0;
            }
        }
        void Sent(Connection p, ByteData data, bool server)
        {
            if (active && server)
            {
                sent.TryGetValue(p, out var n);
                sent[p] = n + data.length;
            }
        }
        void Received(Connection p, ByteData data, bool server)
        {
            if (active && server)
            {
                received.TryGetValue(p, out var n);
                received[p] = n + data.length;
            }
        }
        void OnDestroy()
        {
            if (bound && net)
            {
                net.onPreTick -= Pre;
                if (net.tickModule != null)
                    net.tickModule.onReliablePostTick -= Post;
                if (net.currentTransport != null)
                {
                    net.currentTransport.onDataSent -= Sent;
                    net.currentTransport.onDataReceived -= Received;
                }
            }
        }
    }
}
#endif
