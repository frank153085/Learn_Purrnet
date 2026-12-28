using NUnit.Framework;
using PurrNet.Modules;
using UnityEngine;
using Object = UnityEngine.Object;

namespace PurrNet.Tests
{
    public sealed partial class NetworkIdentityOwnershipTests
    {
        [Test]
        public void DistanceUsesThirtyAndThirtyFiveMetresAndRefreshesAfterThePass()
        {
            var player = _manager.localPlayer;
            var rule = ScriptableObject.CreateInstance<DistanceRule>();
            var rules = ScriptableObject.CreateInstance<NetworkVisibilityRuleSet>();
            var never = ScriptableObject.CreateInstance<NoVisibilityRule>();
            var always = ScriptableObject.CreateInstance<AlwaysVisibleRule>();
            var target = CreateProbe("Visible target");
            try
            {
                _root.gameObject.SetActive(true);
                _server.ManualEarlySpawn(_root, RootId);
                _server.ManualFinalizeSpawn(_root);
                _manager.GetModule<GlobalOwnershipModule>(true).GiveOwnership(_root, player);
                rules.AddRule(_manager, rule);
                rules.AddRule(_manager, never);
                for (int i = 0; i < 3; ++i)
                {
                    target.transform.position = Vector3.right * 31;
                    Assert.IsFalse(rules.CanSee(player, target));
                    target.transform.position = Vector3.right * 30;
                    Assert.IsTrue(rules.CanSee(player, target));
                    Assert.IsTrue(target.TryAddObserver(player));
                    target.transform.position = Vector3.right * 35;
                    Assert.IsTrue(rules.CanSee(player, target));
                    target.transform.position = Vector3.right * 35.01f;
                    Assert.IsFalse(rules.CanSee(player, target));
                    Assert.IsTrue(target.TryRemoveObserver(player));
                }

                DistanceRulePassCache.BeginPass(_manager);
                try
                {
                    Assert.IsFalse(rule.CanSee(player, target));
                    _root.transform.position = target.transform.position;
                    Assert.IsFalse(rule.CanSee(player, target));
                }
                finally { DistanceRulePassCache.EndPass(); }
                Assert.IsTrue(rule.CanSee(player, target));
                rules.RemoveRule(rule);
                Assert.IsFalse(rules.CanSee(player, target));
                rules.AddRule(_manager, always);
                Assert.IsTrue(rules.CanSee(player, target));
            }
            finally
            {
                _server.ManualDespawn(_root);
                Object.DestroyImmediate(target.gameObject);
                Object.DestroyImmediate(never);
                Object.DestroyImmediate(always);
                Object.DestroyImmediate(rule);
                Object.DestroyImmediate(rules);
            }
        }

        [Test]
        public void RemovingAProfileClearsCullingWithoutChangingMembershipOrTheOtherHostRole()
        {
            var lod = _root.gameObject.AddComponent<NetworkLOD>();
            var profile = ScriptableObject.CreateInstance<NetworkLODProfile>();
            try
            {
                lod.profile = profile;
                lod.SetIdentity(_manager, _server, _scene, true, true);
                lod.TriggerSpawnEvent(true);
                lod.TriggerSpawnEvent(false);
                Assert.IsTrue(lod.TryAddObserver(Remote));
                Assert.AreEqual(1, profile.ResolveTier(36 * 36, 0));
                Assert.AreEqual(1, profile.ResolveTier(31 * 31, 1));
                Assert.AreEqual(0, profile.ResolveTier(30 * 30, 1));
                Assert.IsFalse(LODIntervalScheduler.instance.ShouldSendThisTick(lod, Remote, 1, 1));
                Assert.IsTrue(LODIntervalScheduler.instance.ShouldSendThisTick(lod, Remote, 1, 2));
                lod.ApplyTier(Remote, 0, NetworkLODProfile.CulledTier);
                Assert.IsFalse(lod.ShouldSendToPlayer(Remote));
                lod.SetOwnerForRole(true, Remote);
                Assert.AreEqual(0, lod.GetTier(Remote));
                lod.SetOwnerForRole(true, null);
                lod.profile = null;
                Assert.IsTrue(lod.ShouldSendToPlayer(Remote));
                lod.profile = profile;
                Assert.AreEqual(0, lod.GetTier(Remote));
                Assert.IsTrue(lod.IsObserver(Remote));
                lod.TriggerDespawnEvent(false);
                Assert.AreSame(lod, _root.networkLOD);
                lod.TriggerDespawnEvent(true);
                Assert.IsNull(_root.networkLOD);
            }
            finally
            {
                lod.ResetIdentity();
                Object.DestroyImmediate(profile);
            }
        }

        [Test]
        public void SweepCanLoseAllRegistrationsDuringATierCallback()
        {
            var factory = _manager.GetModule<NetworkLODFactory>(true);
            Assert.IsTrue(factory.TryGetModule(_scene, out var module));
            var profile = ScriptableObject.CreateInstance<NetworkLODProfile>();
            var other = new GameObject("Second LOD");
            other.SetActive(false);
            var a = _root.gameObject.AddComponent<NetworkLOD>();
            var b = other.AddComponent<NetworkLOD>();
            var player = _manager.localPlayer;
            try
            {
                a.profile = b.profile = profile;
                a.SetIdentity(_manager, _server, _scene, true, false);
                b.SetIdentity(_manager, _server, _scene, true, false);
                a.TriggerSpawnEvent(true);
                b.TriggerSpawnEvent(true);
                a.transform.position = Vector3.right * 40;
                factory.RegisterAnchor(player, _host.transform);
                int changes = 0;
                a.onLODTierChanged += (_, _, _) =>
                {
                    ++changes;
                    a.TriggerDespawnEvent(true);
                    b.TriggerDespawnEvent(true);
                };
                module.Sweep();
                module.Sweep();
                Assert.AreEqual(1, changes);
                Assert.IsFalse(a.isSpawned || b.isSpawned);
            }
            finally
            {
                factory.UnregisterAnchor(player, _host.transform);
                a.ResetIdentity();
                b.ResetIdentity();
                Object.DestroyImmediate(other);
                Object.DestroyImmediate(profile);
            }
        }
    }
}
