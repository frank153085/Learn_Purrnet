using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Text.RegularExpressions;
using NUnit.Framework;
using PurrNet.Packing;
using PurrNet.Pooling;
using PurrNet.Transports;
using UnityEngine;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace PurrNet.Tests
{
    public sealed partial class NetworkIdentityOwnershipTests
    {
        private T BindBigData<T>(T module) where T : SyncBigData
        {
            BindHost();
            _root.RegisterModuleInternal("files", module.GetType().Name, module, true);
            module.OnSpawn();
            return module;
        }

        private static T BigDataField<T>(SyncBigData module, string name) =>
            (T)typeof(SyncBigData).GetField(name, BindingFlags.NonPublic | BindingFlags.Instance).GetValue(module);

        [TestCase(767, 1)]
        [TestCase(768, 1)]
        [TestCase(769, 2)]
        [TestCase(4096, 6)]
        public void BigDataReassemblesOffsetPartsInReverseOrderAndIgnoresDuplicates(int length, int expected)
        {
            Assert.AreEqual(expected, SyncBigData.CountParts(length));
            var source = new byte[length];
            new System.Random(7701).NextBytes(source);
            var sender = BindBigData(new SyncBigData());
            sender.SetData(source);
            var receiver = new SyncRawFile();
            int ready = 0;
            receiver.onDataChanged += _ => ready++;

            int size = sender.compressedData.Count;
            int count = SyncBigData.CountParts(size);
            var first = sender.GetDataPart(0);
            Assert.IsTrue(receiver.HandleFirstPart(12u, first, count, size));
            Assert.IsFalse(receiver.HandleFirstPart(13u, first, count + 1, size));
            receiver.InsertConfirmedPart(first, -1);
            receiver.InsertConfirmedPart(first, count);
            for (int i = count - 1; i > 0; --i)
            {
                var part = sender.GetDataPart(i);
                Assert.AreEqual(768 * i, part.offset);
                receiver.InsertConfirmedPart(new ByteData(part.data, part.offset, part.length - 1), i);
                Assert.IsFalse(receiver.syncStatus.isDone);
                receiver.InsertConfirmedPart(part, i);
                receiver.InsertConfirmedPart(part, i);
            }
            Assert.IsTrue(receiver.HandleFirstPart(12u, first, count, size));
            Assert.AreEqual(1, ready);
            CollectionAssert.AreEqual(source, receiver.content);
            Assert.IsTrue(BigDataField<BigDataReceiveState>(receiver, "_receivingState").confirmedParts.isDisposed);
            Assert.IsTrue(receiver.HandleFirstPart(13u, default, 0, 0));
            Assert.AreEqual(2, ready);
            Assert.IsNull(receiver.content);
        }

        [TestCase(100)]
        [TestCase(101)]
        [TestCase(300)]
        public void BigDataRequestsEveryMissingIndexOnceAcrossBoundedBatches(int missing)
        {
            using var received = DisposableList<int>.Create();
            received.Add(0);
            received.Add(45);
            int next = 0, index = 0;
            var result = new List<int>();
            int total = missing + 2;
            for (int batch = 0; batch < 3 && next < total; ++batch)
            {
                using var request = DisposableList<Size>.Create();
                SyncBigData.CollectMissingParts(received, total, ref next, ref index, request);
                Assert.AreEqual(Math.Min(100, missing - result.Count), request.Count);
                foreach (var item in request) result.Add(item);
            }
            Assert.AreEqual(missing, result.Count);
            for (int i = 0; i < missing; ++i)
                Assert.AreEqual(i < 44 ? i + 1 : i + 2, result[i]);
        }

        [Test]
        public void BigDataProxySkipsUnavailableRetriesWithoutAdvancingTheOrderedCursor()
        {
            var state = new BigDataState();
            try
            {
                Assert.IsTrue(state.TryStart(1f));
                Assert.IsFalse(state.TryStart(2f));
                Assert.IsTrue(state.TryStart(2.1f));
                using var available = DisposableList<int>.Create();
                available.Add(0);
                available.Add(2);
                using var requests = DisposableList<Size>.Create();
                foreach (int index in new[] { 3, 2, 2, 9 }) requests.Add(index);
                state.Request(requests, 4);
                Assert.AreEqual(2, state.requestedParts.Count);
                Assert.IsTrue(state.TryTakePart(4, available, out var retry));
                Assert.AreEqual(2, retry);
                Assert.IsFalse(state.TryTakePart(4, available, out _));
                Assert.AreEqual(1, state.sentPartsCount);
                available.Insert(1, 1);
                Assert.IsTrue(state.TryTakePart(4, available, out var ordered));
                Assert.AreEqual(1, ordered);
                Assert.AreEqual(2, state.sentPartsCount);
                Assert.AreEqual(3, state.requestedParts[0]);
            }
            finally { state.Release(); }
        }

        [Test]
        public void BigDataProgressCanCancelTheFirstPartBeforeItsAcknowledgement()
        {
            var transfer = new SyncBigData(ownerAuth: true);
            DisposableList<int> received = default;
            int progress = 0;
            transfer.onSyncStatusChanged += _ =>
            {
                ++progress;
                received = BigDataField<BigDataReceiveState>(transfer, "_receivingState").confirmedParts;
                transfer.OnPoolReset();
            };
            var head = new ByteData(new byte[768]);
            Assert.IsFalse(transfer.HandleFirstPart(9u, head, 2, 769));
            Assert.IsTrue(received.isDisposed);
            Assert.AreEqual(0, transfer.compressedData.Count);
            Assert.IsTrue(transfer.HandleFirstPart(10u, head, 2, 769));
            Assert.AreEqual(1, progress);
            transfer.OnPoolReset();
        }

        [Test]
        public void BigDataOnePartBudgetCannotSendASecondPart()
        {
            var transfer = BindBigData(new SyncBigData(maxKBPerSec: 3));
            var players = _manager.GetModule<Modules.PlayersManager>(true);
            var bot = players.CreateBot();
            try
            {
                _root.TryAddObserver(bot);
                var bytes = new byte[4096];
                new System.Random(17).NextBytes(bytes);
                transfer.SetData(bytes);
                transfer.OnObserverAdded(bot);
                var pending = BigDataField<List<BigDataState>>(transfer, "_pending");
                int index = pending.FindIndex(entry => entry.player == bot);
                Assert.GreaterOrEqual(index, 0);
                var state = pending[index];
                state.ConfirmFirstPart();
                state.sentPartsCount = 1;
                pending[index] = state;

                transfer.OnTick(0.125f);
                Assert.AreEqual(1, pending[index].sentPartsCount);
                transfer.OnTick(0.25f);
                Assert.AreEqual(2, pending[index].sentPartsCount);

                var requests = DisposableList<Size>.Create();
                requests.Add(1);
                requests.Add(0);
                transfer.HandlePending(requests, bot);
                var retries = pending[index].requestedParts;
                transfer.OnTick(0.25f);
                Assert.AreEqual(3, pending[index].sentPartsCount);
                Assert.AreEqual(2, retries.Count, "New parts consume the budget before retries.");

                state = pending[index];
                state.sentPartsCount = SyncBigData.CountParts(transfer.compressedData.Count);
                pending[index] = state;
                transfer.OnTick(0.25f);
                Assert.AreEqual(1, retries.Count);
                Assert.AreEqual(0, retries[0]);
                transfer.OnTick(0.25f);
                Assert.IsTrue(retries.isDisposed);
            }
            finally { players.KickPlayer(bot); }
        }

        [Test]
        public void BigDataCancelsPartialDownloadsAndReturnsRetransmissionLists()
        {
            var transfer = new SyncBigData(ownerAuth: true);
            var head = new ByteData(new byte[768], 0, 768);
            Assert.IsTrue(transfer.HandleFirstPart(2u, head, 2, 769));
            var receive = BigDataField<BigDataReceiveState>(transfer, "_receivingState").confirmedParts;
            var pending = BigDataField<List<BigDataState>>(transfer, "_pending");
            DisposableList<int> QueuePart()
            {
                transfer.OnObserverAdded(Remote);
                var parts = DisposableList<Size>.Create();
                parts.Add(1);
                parts.Add(1);
                parts.Add(2);
                transfer.HandlePending(parts, Remote);
                Assert.IsTrue(parts.isDisposed);
                Assert.AreEqual(1, pending.Count);
                Assert.AreEqual(1, pending[0].requestedParts.Count);
                return pending[0].requestedParts;
            }

            var first = QueuePart();
            transfer.OnObserverRemoved(Remote);
            Assert.IsTrue(first.isDisposed);
            var second = QueuePart();
            transfer.OnOwnerChanged(Remote, null, true);
            Assert.IsTrue(second.isDisposed);
            Assert.IsTrue(receive.isDisposed);
            Assert.IsEmpty(pending);
            Assert.AreEqual(0, transfer.compressedData.Count);
            Assert.IsTrue(transfer.HandleFirstPart(3u, head, 2, 769));
            var last = QueuePart();
            transfer.OnPoolReset();
            transfer.OnPoolReset();
            Assert.IsTrue(last.isDisposed);
            Assert.IsEmpty(pending);
            Assert.AreEqual(0f, transfer.progress);
        }

        [Test]
        public void BigDataFileCanRetryTheSameMissingPathAndClearThePreviousContent()
        {
            var file = BindBigData(new SyncRawFile());
            var path = Path.Combine(Application.temporaryCachePath, Guid.NewGuid().ToString("N"));
            try
            {
                file.SetData(new byte[] { 9 });
                LogAssert.Expect(LogType.Warning, new Regex("Cannot sync file"));
                file.filePath = path;
                Assert.IsNull(file.content);
                File.WriteAllBytes(path, new byte[] { 7, 8 });
                file.filePath = path;
                CollectionAssert.AreEqual(new byte[] { 7, 8 }, file.content);
                file.filePath = null;
                Assert.IsNull(file.content);
            }
            finally { File.Delete(path); }
        }

        [Test]
        public void BigDataDecodersRespectNonzeroOffsetAndLeaveExternalTexturesAlone()
        {
            var original = new Texture2D(3, 5);
            Texture2D target = original;
            Sprite sprite = null;
            try
            {
                byte[] png = original.EncodeToPNG();
                var padded = new byte[png.Length + 5];
                Array.Copy(png, 0, padded, 3, png.Length);
                var segment = new ArraySegment<byte>(padded, 3, png.Length);
                var raw = new byte[1];
                new SyncRawFile().FromBytes(segment, ref raw);
                CollectionAssert.AreEqual(png, raw);
                new SyncTextureFile().FromBytes(segment, ref target);
                Assert.AreNotSame(original, target);
                Assert.AreEqual((3, 5), (target.width, target.height));
                new SyncSpriteFile().FromBytes(segment, ref sprite);
                Assert.AreEqual((3, 5), (sprite.texture.width, sprite.texture.height));
            }
            finally
            {
                if (sprite)
                {
                    Object.DestroyImmediate(sprite.texture);
                    Object.DestroyImmediate(sprite);
                }
                if (target && target != original) Object.DestroyImmediate(target);
                Object.DestroyImmediate(original);
            }
        }

        [UnityTest]
        public IEnumerator BigDataTextureCanArriveBeforeSpawnAndIsReplacedWithoutOwningTheSource()
        {
            var first = new Texture2D(4, 4, TextureFormat.RGB24, false);
            var second = new Texture2D(6, 4, TextureFormat.RGB24, false);
            try
            {
                var sync = BindBigData(new SyncTextureAsset { assetToSync = first });
                var decoded = sync.asset;
                Assert.IsTrue(decoded);
                Assert.AreNotSame(first, decoded);
                sync.assetToSync = second;
                var replacement = sync.asset;
                Assert.AreEqual(6, replacement.width);
                sync.assetToSync = null;
                Assert.IsNull(sync.asset);
                yield return null;
                Assert.IsFalse(decoded);
                Assert.IsFalse(replacement);
                Assert.IsTrue(first && second);
            }
            finally
            {
                Object.DestroyImmediate(first);
                Object.DestroyImmediate(second);
            }
        }

        [UnityTest]
        public IEnumerator BigDataSpriteReleasesItsTextureOnReplacementAndPoolReset()
        {
            var input = new Texture2D(4, 4);
            var bytes = input.EncodeToPNG();
            Object.DestroyImmediate(input);
            var file = BindBigData(new SyncSpriteFile());
            file.SetData(bytes);
            var first = file.content;
            var firstImage = first.texture;
            file.SetData(bytes);
            var second = file.content;
            var secondImage = second.texture;
            file.OnDespawned();
            file.OnPoolReset();
            Assert.IsNull(file.content);
            yield return null;
            Assert.IsFalse(first);
            Assert.IsFalse(firstImage);
            Assert.IsFalse(second);
            Assert.IsFalse(secondImage);
        }
    }
}
