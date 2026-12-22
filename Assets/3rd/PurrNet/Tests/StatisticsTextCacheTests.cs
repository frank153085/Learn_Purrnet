using NUnit.Framework;
using UnityEngine;

namespace PurrNet.Tests
{
    public sealed class StatisticsTextCacheTests
    {
        [Test]
        public void SamplesKeepUnitsAndTruncateUsageToThreeDecimals()
        {
            var labels = StatisticsTextCache.Create();
            labels.Update(123, 0, 7, 1.0078125f, 42.0625f);
            Assert.AreEqual("Ping: 123ms", labels.ping);
            Assert.AreEqual("Jitter: 0ms", labels.jitter);
            Assert.AreEqual("Packet Loss: 7%", labels.packetLoss);
            Assert.AreEqual("Upload: 1.007KB/s", labels.upload);
            Assert.AreEqual("Download: 42.062KB/s", labels.download);
        }

        [Test]
        public void OnlyChangedValuesReplaceTheirStrings()
        {
            var labels = StatisticsTextCache.Create();
            labels.Update(100, 3, 0, 1f, 2f);
            string ping = labels.ping;
            string loss = labels.packetLoss;
            string upload = labels.upload;
            string download = labels.download;

            labels.Update(100, 4, 0, 1.0000001f, 2f);
            Assert.AreSame(ping, labels.ping);
            Assert.AreEqual("Jitter: 4ms", labels.jitter);
            Assert.AreSame(loss, labels.packetLoss);
            Assert.AreSame(upload, labels.upload);
            Assert.AreSame(download, labels.download);

            labels.ResetSamples();
            Assert.AreSame(ping, labels.ping);
            labels.Update(100, 4, 0, 1f, 2f);
            Assert.AreNotSame(ping, labels.ping);
            Assert.AreNotSame(download, labels.download);
        }

        [Test]
        public void ServerLabelsUseTheLatestPacketOnTheNextDraw()
        {
            var labels = StatisticsTextCache.Create();
            labels.SetFrameRate(45, 60, 30);
            labels.SetFrameRate(80, 120, 40);
            Assert.AreEqual("Avg FPS: 0", labels.avgFps);

            labels.Update(0, 0, 0, 0f, 0f);
            Assert.AreEqual("Max FPS: 120", labels.maxFps);
            Assert.AreEqual("Avg FPS: 80", labels.avgFps);
            Assert.AreEqual("Min FPS: 40", labels.minFps);

            string average = labels.avgFps;
            labels.SetFrameRate(80, 120, 35);
            labels.Update(0, 0, 0, 0f, 0f);
            Assert.AreSame(average, labels.avgFps);
            Assert.AreEqual("Min FPS: 35", labels.minFps);
        }

        [Test]
        public void ResetKeepsDisplayedAndPendingServerData()
        {
            var labels = StatisticsTextCache.Create();
            labels.SetFrameRate(70, 90, 50);
            labels.Update(0, 0, 0, 0f, 0f);
            string average = labels.avgFps;

            labels.ResetFrameRate();
            labels.Update(0, 0, 0, 0f, 0f);
            Assert.AreSame(average, labels.avgFps);

            labels.SetFrameRate(70, 100, 40);
            labels.ResetSamples();
            labels.ResetFrameRate();
            labels.Update(0, 0, 0, 0f, 0f);
            Assert.AreNotSame(average, labels.avgFps);
            Assert.AreEqual("Avg FPS: 70", labels.avgFps);
            Assert.AreEqual("Max FPS: 100", labels.maxFps);
            Assert.AreEqual("Min FPS: 40", labels.minFps);
        }

        [Test]
        public void VersionTextIsReusedUntilTheVersionChanges()
        {
            var labels = StatisticsTextCache.Create();
            Assert.AreEqual("Version: ", labels.GetVersion(null));
            string first = labels.GetVersion("1.2.3");
            Assert.AreEqual("Version: 1.2.3", first);
            Assert.AreSame(first, labels.GetVersion("1.2.3"));
            Assert.AreEqual("Version: 1.2.4", labels.GetVersion("1.2.4"));
        }

        [Test]
        public void DisconnectedManagerShowsBothDefaultRoutesAndReusesText()
        {
            var go = new GameObject("Statistics test");
            go.SetActive(false);
            try
            {
                var stats = go.AddComponent<StatisticsManager>();
                var labels = StatisticsConnectionLabels.Create();
                labels.Refresh(stats);
                string client = labels.clientText;
                string server = labels.serverText;
                Assert.AreEqual("Client: Disconnected", client);
                Assert.AreEqual("Server: Disconnected", server);

                labels.Refresh(stats);
                Assert.AreSame(client, labels.clientText);
                Assert.AreSame(server, labels.serverText);
            }
            finally
            {
                Object.DestroyImmediate(go);
            }
        }
    }
}
