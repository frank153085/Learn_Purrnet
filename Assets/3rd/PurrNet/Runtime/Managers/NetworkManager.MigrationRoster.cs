using System;
using System.Collections.Generic;
using PurrNet.Logging;
using PurrNet.Modules;
using PurrNet.Transports;
using PurrNet.Utils;
using UnityEngine;

namespace PurrNet
{
    public sealed partial class NetworkManager
    {
        // Owns the return/departure decision for players carried across a promotion.
        internal sealed class HostMigrationRoster
        {
            private readonly NetworkManager _manager;
            private readonly List<PlayerID> _pending = new List<PlayerID>();
            private double _deadline;
            private int _version;
            // Each roster settles once: a departure confirmed from inside a roster event would settle it again.
            private bool _settled;

            public HostMigrationRoster(NetworkManager manager) => _manager = manager;

            public IReadOnlyList<PlayerID> pending => _pending;
            public bool Contains(PlayerID player) => _pending.Contains(player);

            public bool Depart(PlayerID player)
            {
                if (!_pending.Remove(player))
                    return false;

                NotifyDeparture(player);
                SettleRosterIfDone();
                return true;
            }

            // Taken while the promoted client still sees the old session's player list. The promoted player is
            // expected too when its own client reconnects as host.
            public void Capture(PlayerID? promotedLocalPlayer)
            {
                _pending.Clear();
                _version++;
                _settled = false;

                bool localRejoins = _manager._networkRules && _manager._networkRules.ShouldMigrateAsHost();
                var known = _manager.players;
                for (var i = 0; i < known.Count; i++)
                {
                    var player = known[i];
                    if (player.isBot || player.isServer)
                        continue;
                    if (!localRejoins && promotedLocalPlayer.HasValue && player == promotedLocalPlayer.Value)
                        continue;
                    if (!_pending.Contains(player))
                        _pending.Add(player);
                }

                // Players still on their way from an earlier migration of this session, which the last host had not seen.
                if (_manager.TryGetModule(out PlayersManager playersManager, false))
                {
                    var carried = playersManager.carriedPlayers;
                    for (var i = 0; i < carried.Count; i++)
                    {
                        if (!_pending.Contains(carried[i]))
                            _pending.Add(carried[i]);
                    }
                }
            }

            public void Start()
            {
                if (_pending.Count == 0)
                {
                    RaiseRosterSettled();
                    return;
                }

                _deadline = _manager.hostMigrationRejoinTimeout > 0
                    ? Time.unscaledTimeAsDouble + _manager.hostMigrationRejoinTimeout
                    : double.MaxValue;
                Watch(_version);
            }

            private async void Watch(int version)
            {
                try
                {
                    while (version == _version && _pending.Count > 0)
                    {
                        if (!_manager || _manager.serverState != ConnectionState.Connected)
                        {
                            _pending.Clear();
                            return;
                        }

                        if (Time.unscaledTimeAsDouble >= _deadline)
                        {
                            using var departed = Pooling.DisposableList<PlayerID>.Create(_pending);
                            _pending.Clear();
                            for (var i = 0; i < departed.Count; i++)
                                NotifyDeparture(departed[i]);
                            RaiseRosterSettled();
                            return;
                        }

                        await UnityLatestUpdate.NextUpdate();
                    }
                }
                catch (Exception e)
                {
                    PurrLogger.LogException(e);
                }
            }

            // Server-side player joined: a returning player leaves the pending roster.
            public void Returned(PlayerID player)
            {
                if (!_pending.Remove(player))
                    return;

                RaiseRosterEvent(_manager.onHostMigrationPlayerReturned, player);
                SettleRosterIfDone();
            }

            private void SettleRosterIfDone()
            {
                if (_pending.Count == 0)
                    RaiseRosterSettled();
            }

            private void RaiseRosterSettled()
            {
                if (_settled)
                    return;

                _settled = true;
                _version++;
                try
                {
                    _manager.onHostMigrationRosterSettled?.Invoke();
                }
                catch (Exception e)
                {
                    PurrLogger.LogException(e);
                }
            }

            private static void RaiseRosterEvent(Action<PlayerID> evt, PlayerID player)
            {
                try
                {
                    evt?.Invoke(player);
                }
                catch (Exception e)
                {
                    PurrLogger.LogException(e);
                }
            }

            // The player left for good: what a disconnect would have removed under the rules goes now. Runs after the
            // departed event, so a game that hands the objects to someone else first keeps them.
            private void NotifyDeparture(PlayerID player)
            {
                RaiseRosterEvent(_manager.onHostMigrationPlayerDeparted, player);
                try
                {
                    if (_manager.TryGetModule(out GlobalOwnershipModule ownership, true))
                        ownership.RemoveObjectsOfDepartedOwner(player);
                }
                catch (Exception e)
                {
                    PurrLogger.LogException(e);
                }
            }

            public void Clear()
            {
                _pending.Clear();
                _version++;
            }
        }
    }
}
