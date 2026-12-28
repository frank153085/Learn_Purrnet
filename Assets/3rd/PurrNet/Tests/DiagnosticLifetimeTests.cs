using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using NUnit.Framework;
using PurrNet.Profiler;
using UnityEngine;
using Object = UnityEngine.Object;

namespace PurrNet.Tests
{
    public sealed class DiagnosticLifetimeTests
    {
        private bool _paused;
        private int _inspectors;

        [SetUp]
        public void Start()
        {
            Assert.Zero(Statistics.aggregating);
            _inspectors = Statistics.inspecting;
            _paused = Statistics.paused;
            Statistics.paused = false;
        }

        [TearDown]
        public void Restore()
        {
            while (Statistics.aggregating > 0) Statistics.EndAggregation();
            Statistics.paused = _paused;
            Assert.AreEqual(_inspectors, Statistics.inspecting);
        }

        [Test]
        public void NestedInspectorsShareCountersAndIgnorePausedTraffic()
        {
            Statistics.BeginAggregation();
            Statistics.ForwardedBytes(3);
            Statistics.BeginAggregation();
            Statistics.paused = true;
            Statistics.ForwardedBytes(500);
            Statistics.SentBroadcast(typeof(int), new ArraySegment<byte>(new byte[5]));
            Statistics.paused = false;
            Statistics.ForwardedBytes(4);
            var inner = Statistics.EndAggregation().Single();
            Assert.AreEqual((2L, 7L), (inner.sentCount, inner.sentBytes));
            Statistics.ForwardedBytes(6);
            Assert.AreEqual(13, Statistics.EndAggregation().Single().sentBytes);
            Assert.IsEmpty(Statistics.EndAggregation());
            Statistics.BeginAggregation();
            Assert.IsEmpty(Statistics.EndAggregation());
        }

        [Test]
        public void ReleasingAnOldSampleTwiceDoesNotClearTheNextLease()
        {
            var previous = new TickSample();
            previous.Dispose();
            using var current = new TickSample();
            current.forwardedBytes.Add(31);
            previous.Dispose();
            CollectionAssert.AreEqual(new[] { 31 }, current.forwardedBytes);
        }

        [Test]
        public void RepeatedFileProfilerCallbacksDoNotLeakOrCloseAnotherCapture()
        {
            NetworkManager.LoadOrGenerateHashes();
            var go = new GameObject("File profiler test");
            go.SetActive(false);
            var path = Path.Combine(Application.temporaryCachePath, Guid.NewGuid().ToString("N") + ".data");
            try
            {
                var recorder = go.AddComponent<BandwidthProfilerToFile>();
                const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
                var type = typeof(BandwidthProfilerToFile);
                type.GetField("_fileName", flags).SetValue(recorder, path);
                var enable = type.GetMethod("OnEnable", flags);
                var disable = type.GetMethod("OnDisable", flags);
                disable.Invoke(recorder, null);
                Assert.AreEqual(_inspectors, Statistics.inspecting);
                go.SetActive(true);
                enable.Invoke(recorder, null);
                Assert.AreEqual(_inspectors + 1, Statistics.inspecting);
                Statistics.ForwardedBytes(19);
                Statistics.MarkEndOfSampling();
                go.SetActive(false);
                disable.Invoke(recorder, null);
                Assert.AreEqual(_inspectors, Statistics.inspecting);
                using var reader = new BinaryReader(File.OpenRead(path));
                Assert.AreEqual(reader.BaseStream.Length - sizeof(int), reader.ReadInt32());
            }
            finally
            {
                Object.DestroyImmediate(go);
                if (File.Exists(path)) File.Delete(path);
            }
        }

        [Test]
        public void RpcManifestRetainsRegisteredSlotsAndResolvesDescriptions()
        {
            NetworkManager.LoadOrGenerateHashes();
            Assert.Positive(Manifest.Count);
            foreach (var entry in Manifest.Entries)
            {
                Assert.IsTrue(Manifest.TryGet(entry.declaringType, entry.rpcId, out var found));
                Assert.AreEqual(entry.signature.rpcName, found.signature.rpcName);
                Assert.AreEqual(entry.ToString(), Manifest.Describe(entry.declaringType, entry.rpcId));
            }
            Assert.IsFalse(Manifest.TryGet(null, -1, out _));
            StringAssert.Contains("<unknown>", Manifest.Describe(null, -1));
        }

        [Test]
        public void TelemetryOptOutAndBatchModePerformNoNetworkWork()
        {
#if PURRNET_NO_TELEMETRY
            Assert.IsFalse(PurrInternalTelemetry.IsEnabled);
            var method = typeof(PurrInternalTelemetry).GetMethod("SendEvent", BindingFlags.Static | BindingFlags.NonPublic);
            Assert.IsFalse(method.IsDefined(typeof(System.Runtime.CompilerServices.AsyncStateMachineAttribute), false));
            UnityEngine.Debug.Log("TELEMETRY COMPILED OUT");
#else
            if (Application.isBatchMode) Assert.IsFalse(PurrInternalTelemetry.IsEnabled);
#endif
        }

        [Test]
        public void MeasureAggregateAndDisabledCost()
        {
            if (_inspectors != 0) return;
            const int iterations = 100000;
            var segment = new ArraySegment<byte>(new byte[16]);
            var watch = new Stopwatch();
            for (int pair = 0; pair < 4; pair++)
            {
                for (int mode = 0; mode <= 1; mode++)
                {
                    if (mode == 1) Statistics.BeginAggregation();
                    watch.Restart();
                    for (int i = 0; i < iterations; i++)
                        if (Statistics.shouldTrack) Statistics.SentBroadcast(typeof(int), segment);
                    watch.Stop();
                    if (mode == 1) Assert.AreEqual(iterations, Statistics.EndAggregation().Single().sentCount);
                    if (pair > 0)
                        UnityEngine.Debug.Log($"AGGREGATION COST mode={mode} round={pair} calls={iterations} ticks={watch.ElapsedTicks} frequency={Stopwatch.Frequency}");
                }
            }
        }
    }
}
