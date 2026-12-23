using System;
using System.Collections.Generic;
using PurrNet.Logging;
using PurrNet.Modules;
using PurrNet.Transports;

namespace PurrNet
{
    /// <summary>
    /// How the client connection ended.
    /// </summary>
    public readonly struct ClientDisconnectInfo
    {
        /// <summary>The connection that ended.</summary>
        public Connection connection { get; }

        /// <summary>The reason reported by the transport.</summary>
        public DisconnectReason reason { get; }

        /// <summary>
        /// True when this process asked for the disconnect (StopClient, or a promotion or transfer that restarted
        /// the client). False when the server or the network ended the connection.
        /// </summary>
        public bool wasLocalRequest { get; }

        /// <summary>
        /// True when the server kicked this client (<see cref="PurrNet.Modules.PlayersManager.KickPlayer"/>) or
        /// refused its login: the host is still there, so this is not a host loss.
        /// </summary>
        public bool wasKicked { get; }

        public ClientDisconnectInfo(Connection connection, DisconnectReason reason, bool wasLocalRequest)
            : this(connection, reason, wasLocalRequest, false)
        {
        }

        public ClientDisconnectInfo(Connection connection, DisconnectReason reason, bool wasLocalRequest, bool wasKicked)
        {
            this.connection = connection;
            this.reason = reason;
            this.wasLocalRequest = wasLocalRequest;
            this.wasKicked = wasKicked;
        }
    }

    public sealed partial class NetworkManager
    {
        /// <summary>
        /// Fires when the client connection ends, with whether this process asked for it. A lost host shows up
        /// here with <see cref="ClientDisconnectInfo.wasLocalRequest"/> false.
        /// </summary>
        public event Action<ClientDisconnectInfo> onClientDisconnected;

        [NonSerialized] private ClientDisconnectState _clientDisconnect;

        // A refusal can trigger a local stop. Both facts belong to the same disconnect.
        [DontPack]
        private struct ClientDisconnectState
        {
            private bool _localRequest;
            private bool _kicked;

            public void SetLocalRequest(bool requested) => _localRequest = requested;
            public void MarkKicked() => _kicked = true;
            public void Reset() => this = default;

            public ClientDisconnectInfo Consume(Connection connection, DisconnectReason reason)
            {
                var info = new ClientDisconnectInfo(connection, reason, _localRequest, _kicked);
                // Migration and disconnect listeners can immediately start another session.
                Reset();
                return info;
            }
        }

        internal void MarkClientKicked() => _clientDisconnect.MarkKicked();

        private void RaiseClientDisconnected(Connection conn, DisconnectReason reason)
        {
            var info = _clientDisconnect.Consume(conn, reason);

            // The new server does not want this client, so the transfer must not connect it again.
            if (info.wasKicked && isTranferingToNewServer)
                LeaveHostMigration();

            try
            {
                onClientDisconnected?.Invoke(info);
            }
            catch (Exception e)
            {
                PurrLogger.LogException(e);
            }
        }

        /// <summary>
        /// Fires when something calls <see cref="StopClient"/>, also when the client is not connected at that moment,
        /// or <see cref="StopServer"/> during a promotion, when this peer is between the two roles.
        /// The stops PurrNet makes itself during a promotion or transfer do not raise it, so a host migration system
        /// can tell that the player is leaving.
        /// </summary>
        public event Action onClientStopRequested;

        private void RaiseClientStopRequested()
        {
            try
            {
                onClientStopRequested?.Invoke();
            }
            catch (Exception e)
            {
                PurrLogger.LogException(e);
            }
        }

        private void LeaveHostMigration()
        {
            _migration.Leave();
        }

        private void FinishLeavingHostMigration()
        {
            // Take both requests before either start can cause a reentrant callback.
            var starts = _migration.FinishLeaving();
            if (!isActiveAndEnabled)
                return;
            if ((starts & DeferredStart.Server) != 0)
                StartServer();
            if ((starts & DeferredStart.Client) != 0)
                StartClient();
        }

        /// <summary>
        /// When true, a PromoteToServer or TransferToNewServer that gives up (time limit, CancelHostMigration, or
        /// an error) keeps the client state preserved as if <see cref="PreserveClientStateForHostMigration"/> had
        /// been called again, so another attempt can start from the same world. StopClient never keeps it. Call
        /// <see cref="ReleaseClientStateForHostMigration"/> to give up for good. False, the default, cleans the
        /// client up after a failed attempt.
        /// </summary>
        public bool keepClientStateOnFailedHostMigration { get; set; }

        /// <summary>True while client state is kept for a host migration that has not started or completed.</summary>
        public bool isClientStatePreservedForHostMigration => _migration.preserveClient;

        // ---- Roster of the players a promoted host waits for ----

        private HostMigrationRoster _roster;
        private HostMigrationRoster migrationRoster => _roster ??= new HostMigrationRoster(this);

        /// <summary>
        /// On a promoted host: how long players from the old session have to reconnect before they count as
        /// departed, in seconds. 0 waits until each is confirmed with
        /// <see cref="ConfirmHostMigrationPlayerDeparture"/>. Defaults to 30.
        /// </summary>
        public float hostMigrationRejoinTimeout { get; set; } = 30f;

        /// <summary>
        /// On a promoted host: players from the old session that have not reconnected yet, the promoted player's
        /// own client included when it migrates as host. Empty once the roster settled, and on every other peer.
        /// A listen host's own player is in it too, since a client cannot tell which player hosted: a migration
        /// system that knows the old host is gone confirms it with <see cref="ConfirmHostMigrationPlayerDeparture"/>.
        /// </summary>
        public IReadOnlyList<PlayerID> hostMigrationPendingPlayers => migrationRoster.pending;

        /// <summary>True on a promoted host while some players from the old session have not reconnected or departed.</summary>
        public bool isHostMigrationRosterPending => _roster?.pending.Count > 0;

        /// <summary>
        /// On a promoted host: a player from the old session reconnected. Fires after the player joined event.
        /// </summary>
        public event Action<PlayerID> onHostMigrationPlayerReturned;

        /// <summary>
        /// On a promoted host: a player from the old session will not be waited for any longer, because the
        /// rejoin timeout passed or <see cref="ConfirmHostMigrationPlayerDeparture"/> was called.
        /// </summary>
        public event Action<PlayerID> onHostMigrationPlayerDeparted;

        /// <summary>
        /// On a promoted host: every player from the old session has returned or departed. Also fires right after
        /// the promotion when nobody else was in the session.
        /// </summary>
        public event Action onHostMigrationRosterSettled;

        /// <summary>
        /// True while this server is one a client became through <see cref="PromoteToServer"/>: the objects of the old
        /// session, players' avatars included, are still here. False once the server stops.
        /// </summary>
        public bool isPromotedHost { get; private set; }

        /// <summary>True when <paramref name="player"/> is from the old session and has not reconnected to this promoted host yet.</summary>
        public bool IsHostMigrationPlayerPending(PlayerID player) => _roster?.Contains(player) == true;

        /// <summary>
        /// Stops waiting for <paramref name="player"/> on a promoted host, for example when the lobby says they left.
        /// Returns false when the player was not pending.
        /// </summary>
        public bool ConfirmHostMigrationPlayerDeparture(PlayerID player) => _roster?.Depart(player) == true;

        // A promoted host's own client logs in with the cookie its player had, once, so it keeps its id when cookies
        // live with the connection and the old one went with it.
        private void CarryPromotedPlayersCookie(CookiesModule cookies)
        {
            if (!isPromotedHost || !TryGetModule(out PlayersManager serverPlayers, true))
                return;

            var cookie = serverPlayers.promotedLocalCookie;
            serverPlayers.promotedLocalCookie = null;
            if (!string.IsNullOrEmpty(cookie) && cookies.Get(AuthModule.CONNECTION_COOKIE_KEY) == null)
                cookies.Set(AuthModule.CONNECTION_COOKIE_KEY, cookie, false);
        }
    }
}
