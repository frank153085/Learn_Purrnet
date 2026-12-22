using NUnit.Framework;
using PurrNet.Transports;

namespace PurrNet.Tests
{
    public sealed class PurrTransportNatTests
    {
        [Test]
        public void PunchRetriesStopOnIntroductionButTokenKeepsItsOriginalDeadline()
        {
            var punch = new PurrTransport.PunchSession("token", 1, 10f);
            Assert.IsTrue(punch.ShouldSend(10f));
            punch.Sent(10f);
            Assert.IsFalse(punch.ShouldSend(10.49f));
            Assert.IsTrue(punch.ShouldSend(10.5f));

            punch.MarkIntroduced();
            Assert.IsFalse(punch.ShouldSend(11f));
            Assert.IsFalse(punch.Expired(15.99f));
            Assert.IsTrue(punch.Expired(16f));
        }

        [TestCase(true)]
        [TestCase(false)]
        public void ClientCommitsOneRouteAndOnlyAnEstablishedPeerEndsTheSession(bool direct)
        {
            var client = new PurrTransport.ClientNatState();
            Assert.IsFalse(client.TryResolve(direct));
            client.WaitForPeer(3f);
            Assert.IsFalse(client.TimedOut(2.99f));
            Assert.IsTrue(client.TimedOut(3f));

            Assert.IsTrue(client.TryResolve(direct));
            Assert.IsFalse(client.TimedOut(4f));
            Assert.IsFalse(client.TryResolve(!direct));
            Assert.AreEqual(direct, client.DetachPeer());
            Assert.IsFalse(client.DetachPeer());
            Assert.AreEqual(direct, client.direct, "The disconnect callback still sees the chosen route.");
        }

        [Test]
        public void HostResolvesConnectionsIndependentlyAndClearsTokensOnStop()
        {
            var host = new PurrTransport.HostNatState();
            host.BeginPunch("token", 1, 0f);
            host.BeginPunch("token", 2, 0f);
            Assert.IsTrue(host.HasCandidate(1));
            Assert.IsFalse(host.HasCandidate(2));

            host.WaitForPeer(1, 3f);
            host.WaitForPeer(2, 3f);
            host.Resolve(1, true);
            Assert.IsTrue(host.IsDirect(1));
            Assert.IsFalse(host.IsPending(1));
            Assert.IsTrue(host.IsPending(2));
            host.Resolve(2, false);
            Assert.IsFalse(host.IsPending(2));
            Assert.AreEqual(1, host.directCount);

            host.RemoveConnection(1);
            Assert.AreEqual(0, host.directCount);
            host.WaitForPeer(3, 5f);
            host.Clear();
            Assert.IsFalse(host.IsPending(3));
            Assert.IsFalse(host.HasCandidate(1));
        }
    }
}
