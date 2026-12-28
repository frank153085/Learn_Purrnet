using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using NUnit.Framework;
using PurrNet.Authentication;
using PurrNet.Modules;
using PurrNet.Packing;
using PurrNet.Transports;
using UnityEngine;
using UnityEngine.TestTools;

namespace PurrNet.Tests
{
    public sealed partial class PlayersManagerReconnectTests
    {
        [Test]
        public void PlainLoginConsumesOnlyOneWaitingConnectionAndRetiresItsData()
        {
            Promote();
            int completed = 0;
            _auth.onConnection += (_, _) => completed++;
            var payload = new AuthenticationRequest
            {
                cookie = "connection-first",
                version = NetworkManager.version ?? "v?",
                connectionData = new Dictionary<string, string> { ["scene"] = "first" }
            };
            _auth.OnConnected(First, true);
            Receive(payload, First);
            payload.connectionData["scene"] = "duplicate";
            Receive(payload, First);
            Assert.AreEqual(1, completed);
            Assert.IsTrue(_auth.TryGetConnectionData(First, "scene", out var scene));
            Assert.AreEqual("first", scene);
            Disconnect(First);
            Receive(payload, First);
            Assert.AreEqual(1, completed);
            Assert.IsFalse(_auth.TryGetConnectionData(First, "scene", out _));
            Assert.IsEmpty(_players.players);
        }

        [Test]
        public void DisableClearsThePreviousWaitingList()
        {
            Promote();
            _auth.OnConnected(First, true);
            _auth.Disable(true);
            _auth.Enable(true);
            Receive(new AuthenticationRequest { version = NetworkManager.version ?? "v?" }, First);
            Assert.IsEmpty(_players.players);
            Login(First, "restarted");
            Assert.AreEqual(1, _players.players.Count);
        }

        [TestCase(VersionMismatchBehaviour.Warning)]
        [TestCase(VersionMismatchBehaviour.Deny)]
        public void VersionPolicySurvivesSynchronousDenialDisconnect(VersionMismatchBehaviour policy)
        {
            var manager = _go.GetComponent<NetworkManager>();
            var rules = ScriptableObject.CreateInstance<NetworkRules>();
            var version = typeof(NetworkManager).GetProperty(nameof(NetworkManager.version));
            string saved = NetworkManager.version;
            try
            {
                version.SetValue(null, "test-server");
                typeof(NetworkRules).GetField("_defaultMiscRules", BindingFlags.Instance | BindingFlags.NonPublic)
                    .SetValue(rules, new MiscRules { versionMismatchBehaviour = policy });
                manager.SetNetworkRules(rules);
                Promote();
                var denials = new List<DenialKind>();
                _auth.onAuthenticationDenied += (conn, kind, _) =>
                {
                    denials.Add(kind);
                    Disconnect(conn);
                };
                _auth.OnConnected(First, true);
                bool deny = policy == VersionMismatchBehaviour.Deny;
                LogAssert.Expect(deny ? LogType.Error : LogType.Warning, new Regex("Client version mismatch"));
                Receive(new AuthenticationRequest { cookie = "versioned", version = "test-client" }, First);
                Assert.AreEqual(!deny, _players.TryGetPlayer(First, out _));
                if (deny)
                {
                    CollectionAssert.AreEqual(new[] { DenialKind.VersionMismatch }, denials);
                    Login(First, "matching-version");
                }
                else Assert.IsEmpty(denials);
                Assert.AreEqual(1, _players.players.Count);
            }
            finally
            {
                version.SetValue(null, saved);
                Object.DestroyImmediate(rules);
            }
        }

        [Test]
        public void AReplacementSharedCookieRetiresTheEarlierPeerMapping()
        {
            JoinPeer(Peer, First, "before-transfer");
            _players.TransferToNewServer();
            JoinPeer(Peer, Second, "after-transfer");
            _players.TransferToNewServer();
            CollectionAssert.AreEqual(new[] { Peer }, _players.carriedPlayers);
            Promote();
            Assert.AreNotEqual(Peer, Login(new Connection(3), "before-transfer"));
            Assert.AreEqual(Peer, Login(new Connection(4), "after-transfer"));
        }

        private sealed class DelayedAuthentication : AuthenticationBehaviour<string>
        {
            public readonly List<TaskCompletionSource<AuthenticationResponse>> attempts = new();

            protected override Task<AuthenticationRequest<string>> GetClientPayload() =>
                Task.FromResult(new AuthenticationRequest<string>("test"));

            protected override Task<AuthenticationResponse> ValidateClientPayload(Connection conn, string payload)
            {
                var completion = new TaskCompletionSource<AuthenticationResponse>();
                attempts.Add(completion);
                return completion.Task;
            }

            protected override void UnAuthenticateClient(Connection conn) { }
        }

        private void RequestValidation(string cookie)
        {
            using var body = BitPackerPool.Get();
            Packer<string>.Write(body, NetworkManager.version ?? "v?");
            Packer<string>.Write(body, "test");
            Receive(new AuthenticationRequestData { cookie = cookie, payload = body.ToByteData() }, First);
        }

        private sealed class RejectOnce : AuthenticationBehaviour<string, int>
        {
            private bool _rejected;

            protected override Task<AuthenticationRequest<string>> GetClientPayload() =>
                Task.FromResult(new AuthenticationRequest<string>("test"));

            protected override Task<AuthenticationResponse<int>> ValidateClientPayload(Connection conn, string payload)
            {
                if (_rejected) return Task.FromResult(AuthenticationResponse<int>.Accept());
                _rejected = true;
                return Task.FromResult(AuthenticationResponse<int>.Deny(42));
            }

            protected override void UnAuthenticateClient(Connection conn) { }
        }

        [Test]
        public void TypedDenialCompletesWithoutRejectingTheReplacementConnection()
        {
            var authenticator = _go.AddComponent<RejectOnce>();
            _go.GetComponent<NetworkManager>().authenticator = authenticator;
            var responses = new List<bool>();
            authenticator.onAuthenticationComplete += (_, response) => responses.Add(response.success);
            var reasons = new List<int?>();
            authenticator.onDeniedByServer += (_, reason) => reasons.Add(reason);
            Promote();
            _auth.onAuthenticationDenied += (conn, kind, data) =>
            {
                authenticator.OnDenialReceived(kind, data);
                Disconnect(conn);
                _auth.OnConnected(conn, true);
            };
            _auth.OnConnected(First, true);
            RequestValidation("rejected");
            CollectionAssert.AreEqual(new int?[] { 42 }, reasons);
            CollectionAssert.AreEqual(new[] { false }, responses);
            RequestValidation("replacement");
            CollectionAssert.AreEqual(new[] { false, true }, responses);
            Assert.IsTrue(_players.TryGetAuthenticatedPlayer(First, out _));
        }

        [UnityTest]
        public IEnumerator OldValidationCannotCompleteAReusedConnectionId()
        {
            var authenticator = _go.AddComponent<DelayedAuthentication>();
            _go.GetComponent<NetworkManager>().authenticator = authenticator;
            Promote();
            _auth.OnConnected(First, true);
            RequestValidation("first");
            RequestValidation("duplicate");
            Assert.AreEqual(1, authenticator.attempts.Count);
            Disconnect(First);
            _auth.OnConnected(First, true);
            RequestValidation("replacement");
            Assert.AreEqual(2, authenticator.attempts.Count);

            authenticator.attempts[0].SetResult(true);
            yield return null;
            Assert.IsEmpty(_players.players);
            authenticator.attempts[1].SetResult(true);
            yield return null;
            Assert.IsTrue(_players.TryGetAuthenticatedPlayer(First, out var player));
            Assert.IsTrue(_players.TryGetCookie(player, out var cookie));
            Assert.AreEqual("replacement", cookie);
        }
    }
}
