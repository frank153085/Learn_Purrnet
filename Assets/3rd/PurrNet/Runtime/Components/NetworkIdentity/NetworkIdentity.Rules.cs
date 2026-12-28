using JetBrains.Annotations;
using PurrNet.Collections;
using PurrNet.Logging;
using UnityEngine;

namespace PurrNet
{
    public partial class NetworkIdentity
    {
        [SerializeField, HideInInspector] private NetworkRules _networkRules;
        [SerializeField, HideInInspector] private NetworkVisibilityRuleSet _visitiblityRules;

        /// <summary>
        /// Whitelist of players that can interact with this identity.
        /// This doesn't block visibility for others but rather enforces visibility for these players.
        /// </summary>
        [UsedImplicitly] public IReadonlyHashSet<PlayerID> whitelist => _observerState.whitelist;

        /// <summary>
        /// Blacklist of players that can't interact with this identity.
        /// </summary>
        [UsedImplicitly] public IReadonlyHashSet<PlayerID> blacklist => _observerState.blacklist;

        public bool WhitelistPlayer(PlayerID player)
        {
            if (!isServer)
            {
                PurrLogger.LogError(
                    $"Tried to whitelist player `{player}` on `{this}` but only the server can modify the whitelist.", this);
                return false;
            }

            if (_observerState.whitelist.Add(player))
            {
                _subscriptions.MarkVisibilityDirty(this, player);
                return true;
            }
            return false;
        }

        public bool BlacklistPlayer(PlayerID player)
        {
            if (!isServer)
            {
                PurrLogger.LogError(
                    $"Tried to blacklist player `{player}` on `{this}` but only the server can modify the blacklist.", this);
                return false;
            }

            if (_observerState.blacklist.Add(player))
            {
                _subscriptions.MarkVisibilityDirty(this, player);
                return true;
            }
            return false;
        }

        public bool RemoveWhitelistPlayer(PlayerID player)
        {
            if (!isServer)
            {
                PurrLogger.LogError(
                    $"Tried to remove player `{player}` from whitelist on `{this}` but only the server can modify the whitelist.", this);
                return false;
            }

            if (_observerState.whitelist.Remove(player))
            {
                _subscriptions.MarkVisibilityDirty(this, player);
                return true;
            }
            return false;
        }

        public bool RemoveBlacklistPlayer(PlayerID player)
        {
            if (!isServer)
            {
                PurrLogger.LogError(
                    $"Tried to remove player `{player}` from blacklist on `{this}` but only the server can modify the blacklist.", this);
                return false;
            }

            if (_observerState.blacklist.Remove(player))
            {
                _subscriptions.MarkVisibilityDirty(this, player);
                return true;
            }
            return false;
        }

        public NetworkRules networkRules =>
            _networkRules ? _networkRules : networkManager ? networkManager.networkRules : null;

        /// <summary>
        /// Override the per-identity <see cref="NetworkRules"/> that this identity uses, taking
        /// precedence over the <see cref="NetworkManager"/>'s default rules. Pass <c>null</c> to
        /// fall back to the manager's rules. Set this before spawn for predictable behavior;
        /// runtime changes only affect rule queries made after the call.
        /// </summary>
        public void SetNetworkRules(NetworkRules rules)
        {
            _networkRules = rules;
        }

        /// <summary>
        /// Override the per-identity visibility ruleset, taking precedence over the
        /// <see cref="NetworkManager"/>'s default visibility rules. Pass <c>null</c> to fall back.
        /// </summary>
        public void SetVisibilityRules(NetworkVisibilityRuleSet rules)
        {
            if (rules && !rules.isInitialized && networkManager)
            {
                rules = Instantiate(rules);
                rules.Setup(networkManager);
            }

            _visitiblityRules = rules;
        }

        [UsedImplicitly]
        public NetworkVisibilityRuleSet visibilityRules => _visitiblityRules ? _visitiblityRules :
            networkManager ? networkManager.visibilityRules : null;

        public NetworkVisibilityRuleSet GetOverrideOrDefault(NetworkVisibilityRuleSet defaultValue)
        {
            return _visitiblityRules ? _visitiblityRules : defaultValue;
        }

        public bool HasDespawnAuthority(PlayerID player, bool asServer)
        {
            var rules = networkRules;
            return rules && rules.HasDespawnAuthority(this, player, asServer);
        }

        public bool HasSpawnAuthority(NetworkManager manager, bool asServer)
        {
            var rules = GetNetworkRules(manager);
            return rules && rules.HasSpawnAuthority(manager, asServer);
        }

        public bool ShouldDespawnOnOwnerDisconnect()
        {
            var rules = networkRules;
            return rules && rules.ShouldDespawnOnOwnerDisconnect();
        }

        // Spawn checks can run before this identity is bound to the supplied manager.
        private NetworkRules GetNetworkRules(NetworkManager manager)
        {
            return _networkRules ? _networkRules : manager.networkRules;
        }

        public bool ShouldClientGiveOwnershipOnSpawn(NetworkManager manager)
        {
            var rules = GetNetworkRules(manager);
            return rules && rules.ShouldClientGiveOwnershipOnSpawn();
        }

        public bool ShouldAutoSpawnOnInstantiate(NetworkManager manager, bool isAsync)
        {
            var rules = GetNetworkRules(manager);

            if (!rules)
                return true;

            return isAsync ? rules.ShouldAutoSpawnOnInstantiateAsync() : rules.ShouldAutoSpawnOnInstantiate();
        }

        public bool ShouldPlayRPCsWhenDisabled()
        {
            var rules = networkRules;
            return rules && rules.ShouldPlayRPCsWhenDisabled();
        }

        public bool ShouldPropagateToChildren()
        {
            var rules = networkRules;
            return rules && rules.ShouldPropagateToChildren();
        }

        public bool ShouldOverrideExistingOwnership(bool asServer)
        {
            var rules = networkRules;
            return rules && rules.ShouldOverrideExistingOwnership(this, asServer);
        }

        public bool HasPropagateOwnershipAuthority()
        {
            var rules = networkRules;
            return rules && rules.HasPropagateOwnershipAuthority(this);
        }

        public bool HasChangeParentAuthority(bool asServer)
        {
            var rules = networkRules;
            return rules && rules.HasChangeParentAuthority(this, localPlayer, asServer);
        }

        public bool HasChangeParentAuthority(PlayerID player, bool asServer)
        {
            var rules = networkRules;
            return rules && rules.HasChangeParentAuthority(this, player, asServer);
        }


        public bool HasTransferOwnershipAuthority(bool asServer)
        {
            var rules = networkRules;
            return rules && rules.HasTransferOwnershipAuthority(this, localPlayer, asServer);
        }

        public bool HasTransferOwnershipAuthority(PlayerID player, bool asServer)
        {
            var rules = networkRules;
            return rules && rules.HasTransferOwnershipAuthority(this, player, asServer);
        }

        public bool HasGiveOwnershipAuthority(bool asServer)
        {
            var rules = networkRules;
            return rules && rules.HasGiveOwnershipAuthority(this, asServer);
        }

        public bool HasRemoveOwnershipAuthority(PlayerID player, bool asServer)
        {
            var rules = networkRules;
            return rules && rules.HasRemoveOwnershipAuthority(this, player, asServer);
        }

        internal bool TryAddObserver(PlayerID player)
        {
            if (_observerState.members.Contains(player) || _observerState.pending?.Contains(player) == true)
                return false;

            if (_observerState.active.Count == 0 && networkManager)
            {
                int players = networkManager.playerCount;
                if (_observerState.active.Capacity < players)
                    _observerState.active.Capacity = players;
            }

            _observerState.active.Add(player);
            _observerState.members.Add(player);
            BeginObserverSnapshots(player);
            observersVersion++;
            return true;
        }

        // The entire batch may already be visible when the first user callback writes.
        // Mark each recipient at admission, before even the pre-add callbacks run.
        private void BeginObserverSnapshots(PlayerID player)
        {
            foreach (var module in _moduleRegistry.registered)
                module.awaitingSnapshot?.Add(player);
        }

        private void EndObserverSnapshots(PlayerID player)
        {
            foreach (var module in _moduleRegistry.registered)
                module.awaitingSnapshot?.Remove(player);
        }

        internal bool TryRemoveObserver(PlayerID player)
        {
            if (_observerState.members.Remove(player))
            {
                _observerState.active.Remove(player);
                EndObserverSnapshots(player);
                observersVersion++;
                return true;
            }

            return TryRemovePendingObserver(player);
        }

        internal void SetMutedObserver(PlayerID player, bool muted) => _observerState.SetMuted(player, muted);

        internal bool TryRemoveMutedObserver(PlayerID player) => _observerState.TryRemoveMuted(player);

        internal bool TryMoveObserverToPending(PlayerID player)
        {
            if (!_observerState.members.Remove(player))
                return false;

            _observerState.active.Remove(player);
            EndObserverSnapshots(player);
            observersVersion++;
            _observerState.AddPending(player);
            return true;
        }

        internal bool TryPromotePendingObserver(PlayerID player)
        {
            if (!_observerState.TryRemovePending(player))
                return false;

            if (_observerState.members.Add(player))
            {
                _observerState.active.Add(player);
                BeginObserverSnapshots(player);
                observersVersion++;
            }
            return true;
        }

        internal bool TryRemovePendingObserver(PlayerID player) => _observerState.TryRemovePending(player);
    }
}
