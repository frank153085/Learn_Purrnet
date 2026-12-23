using System;
using PurrNet.Logging;
using PurrNet.Transports;
using PurrNet.Utils;
using UnityEngine;

namespace PurrNet
{
    public sealed partial class NetworkManager
    {
        private const string MigrationLogSource = nameof(NetworkManager) + ".cs";

        private HostMigrationState _migration;
        private bool keepClientModules => _migration.preserveClient || isPromotingToServer || isTranferingToNewServer;

        [Flags]
        private enum DeferredStart : byte
        {
            None = 0,
            Server = 1,
            Client = 2
        }

        private struct HostMigrationState
        {
            public bool preserveClient;

            // Until the new socket listens, failed probes must not reach the old session.
            public bool probingListen;
            public bool resetOnLogin;

            // A cancellation affects every current run, never one started afterwards.
            private int _cancels;

            public HostMigrationRun Begin(string operation)
            {
                preserveClient = false;
                return new HostMigrationRun(operation, Time.unscaledTimeAsDouble, _cancels);
            }

            public void Cancel() => _cancels++;
            public bool WasCancelled(HostMigrationRun run) => _cancels != run.cancels;

            // null allows starts immediately. While leaving, requests are collected
            // until abort finishes so its shutdown cannot stop the next session.
            private DeferredStart? _startsAfterLeaving;
            public bool leaving => _startsAfterLeaving.HasValue;

            public void Leave()
            {
                _startsAfterLeaving ??= DeferredStart.None;
                Cancel();
            }

            public bool DeferStart(DeferredStart role)
            {
                if (!leaving)
                    return false;

                _startsAfterLeaving |= role;
                return true;
            }

            public void CancelStart(DeferredStart role) => _startsAfterLeaving &= ~role;

            public DeferredStart FinishLeaving()
            {
                var pending = _startsAfterLeaving.GetValueOrDefault();
                _startsAfterLeaving = null;
                return pending;
            }
        }

        private const float PromoteToServerStartRetryIntervalSeconds = 0.1f;

        public bool isPromotingToServer { get; private set; }

        /// <summary>
        /// Seconds PromoteToServer or TransferToNewServer keeps retrying before it gives up (stops the client and the
        /// server, as on an exception). 0, the default, retries until it succeeds or CancelHostMigration is called.
        /// </summary>
        public float hostMigrationTimeout { get; set; }

        private readonly struct HostMigrationRun
        {
            public readonly string operation;
            public readonly double startedAt;
            public readonly int cancels;

            public HostMigrationRun(string operation, double startedAt, int cancels)
            {
                this.operation = operation;
                this.startedAt = startedAt;
                this.cancels = cancels;
            }
        }

        /// <summary>
        /// Stops a PromoteToServer or TransferToNewServer that is still waiting or retrying, for example when the new
        /// host never comes up. The client and the server are stopped, as on an exception. Does nothing otherwise.
        /// </summary>
        public void CancelHostMigration()
        {
            _migration.Cancel();
        }

        private bool ShouldAbortHostMigration(HostMigrationRun run)
        {
            if (_migration.WasCancelled(run))
            {
                PurrLogger.LogWarning($"{run.operation} cancelled.", filePath: MigrationLogSource);
                return true;
            }

            if (hostMigrationTimeout > 0 && Time.unscaledTimeAsDouble - run.startedAt > hostMigrationTimeout)
            {
                PurrLogger.LogWarning($"{run.operation} gave up after {hostMigrationTimeout:0.#} seconds.",
                    filePath: MigrationLogSource);
                return true;
            }

            return false;
        }

        /// <summary>
        /// Waits a frame at a time until done returns true or waitUntil passes. Returns false once the migration is
        /// cancelled or out of time. That check runs before done on every frame, the last one included, so a true result
        /// can be acted on straight away (accept success, restart the transport) without the deadline having passed.
        /// </summary>
        private async System.Threading.Tasks.Task<bool> WaitForHostMigration(HostMigrationRun run, Func<bool> done,
            double waitUntil = double.MaxValue)
        {
            while (true)
            {
                if (ShouldAbortHostMigration(run))
                    return false;

                if (done() || Time.unscaledTimeAsDouble >= waitUntil)
                    return true;

                await UnityLatestUpdate.NextUpdate();
            }
        }

        /// <summary>
        /// Keeps the current client modules alive while an external host migration system
        /// prepares transport state before calling PromoteToServer or TransferToNewServer.
        /// </summary>
        public void PreserveClientStateForHostMigration()
        {
            _migration.preserveClient = true;
            _clientBindings.cleanupPending = false;
        }

        /// <summary>
        /// Releases a pending host migration preservation request when migration preparation fails.
        /// </summary>
        public void ReleaseClientStateForHostMigration()
        {
            _migration.preserveClient = false;

            if (_transportBinding.layer != null && _transportBinding.layer.clientState == ConnectionState.Disconnected)
                _clientBindings.cleanupPending = true;
        }

        /// <summary>
        /// Transitions the current NetworkManager instance into acting as a server.
        /// This method is used to promote the local instance from a client state
        /// into a server state, enabling server-specific functionalities.
        /// Great for host migration.
        /// It's your responsibility to prepare the transport for this transition.
        /// </summary>
        [ContextMenu("Promote To Server"), PurrContextButton, StripInClientOnlyBuild]
        public async void PromoteToServer()
        {
            if (isPromotingToServer)
                return;

            if (isTranferingToNewServer)
            {
                PurrLogger.LogError("Cannot promote to server during a transfer to a new server. Cancel it first with CancelHostMigration().",
                    filePath: MigrationLogSource);
                return;
            }

            if (serverState != ConnectionState.Disconnected)
            {
                PurrLogger.LogError("Cannot promote to server, you already are a server.",
                    filePath: MigrationLogSource);
                return;
            }

            // Set and cleared only here, around the call that owns it: a call that returned above must not clear the
            // flag of the promotion that is still running.
            isPromotingToServer = true;
            bool promoted = false;

            try
            {
                promoted = await PromoteToServerAsync();
            }
            catch (Exception e)
            {
                PurrLogger.LogException(e);
            }
            finally
            {
                isPromotingToServer = false;
            }

            // After the flag is cleared, since RunPendingCleanup keeps the modules while a promotion is running.
            if (!promoted)
            {
                _roster?.Clear();
                try
                {
                    await AbortHostMigrationAsync();
                }
                finally
                {
                    _migration.probingListen = false;
                    FinishLeavingHostMigration();
                }
            }
        }

        private async System.Threading.Tasks.Task<bool> PromoteToServerAsync()
        {
            var run = _migration.Begin(nameof(PromoteToServer));

            // The old session's players, while this client still sees them.
            migrationRoster.Capture(isLocalPlayerReady ? localPlayer : (PlayerID?)null);

            StopServerRole();
            StopClientRole();

            if (!await WaitForHostMigration(run, IsClientAndServerDisconnected))
                return false;

            // Listen first; the client modules move to the server once the socket is up (OnConnectionState). On
            // failure the probe stays on until the abort has stopped the socket, so its events never reach the
            // server modules that were never registered.
            _migration.probingListen = true;
            _messagePump.ResetSendClock();
            _transport.StartServerInternalOnly();

            while (true)
            {
                var nextRetryAt = Time.unscaledTimeAsDouble + PromoteToServerStartRetryIntervalSeconds;
                if (!await WaitForHostMigration(run, () => serverState == ConnectionState.Connected, nextRetryAt))
                    return false;

                if (serverState == ConnectionState.Connected)
                    break;

                if (serverState == ConnectionState.Disconnected)
                    _transport.StartServerInternalOnly();
            }

            // A transport that reports Connected outside its state event never ended the probe.
            if (_migration.probingListen)
            {
                _migration.probingListen = false;
                InternalRegisterServerModules();
                OnConnectionState(ConnectionState.Connecting, true);
                OnConnectionState(ConnectionState.Connected, true);
            }

            _serverModules.PostPromoteToServer();

            if (_migration.leaving)
                return false;

            _clientBindings.cleanupPending = false;
            isPromotingToServer = false;
            isPromotedHost = true;

            migrationRoster.Start();

            if (_networkRules && _networkRules.ShouldMigrateAsHost())
                StartClient();

            return true;
        }

        public bool isTranferingToNewServer { get; private set; }

        private bool IsClientAndServerDisconnected()
        {
            return clientState == ConnectionState.Disconnected && serverState == ConnectionState.Disconnected;
        }

        // Connected to the new server, which has not accepted the login yet: the client still holds the old session.
        private bool isLoggingInToNewServer => _migration.resetOnLogin && clientState == ConnectionState.Connected;

        /// <summary>The new server accepted the login: drop the old session's client state before applying it.</summary>
        internal void ResetClientForNewServer()
        {
            if (!_migration.resetOnLogin)
                return;

            _migration.resetOnLogin = false;
            _clientModules.TransferToNewServer();
        }

        private async System.Threading.Tasks.Task AbortHostMigrationAsync()
        {
            StopClientRole();
            StopServerRole();

            // The client modules are still the old session's (a promotion moves them only once it listens, a
            // transfer resets them only once it logs in), so they can wait for another attempt.
            bool keepClient = keepClientStateOnFailedHostMigration && !_migration.leaving && _clientModules.hasModules;
            if (keepClient)
                _migration.preserveClient = true;

            if (!keepClient && clientState == ConnectionState.Disconnected && _clientModules.hasModules)
                _clientBindings.cleanupPending = true;
            if (serverState == ConnectionState.Disconnected && _serverModules.hasModules)
                _serverBindings.cleanupPending = true;

            // Nothing ticks once both are down, and the tick is what finishes a stop's cleanup: a server whose listen
            // socket never opened would stay Disconnecting for good, and StartServer would refuse to run again. A
            // transport can also finish disconnecting some frames later, which starts another cleanup, so this waits
            // for the transport as well.
            var giveUpAt = Time.unscaledTimeAsDouble + 5d;
            while (true)
            {
                RunPendingCleanup();
                if (IsClientAndServerDisconnected() && !_clientBindings.cleanupPending && !_serverBindings.cleanupPending)
                    break;
                if (Time.unscaledTimeAsDouble >= giveUpAt)
                {
                    PurrLogger.LogWarning("Host migration abort timed out waiting for the transport to disconnect.",
                        filePath: MigrationLogSource);
                    break;
                }
                await UnityLatestUpdate.NextUpdate();
            }
        }

        private const float TransferToNewServerConnectRetryIntervalSeconds = 2f;

        // A connection that is still being made gets this long before it is started over.
        private const float TransferToNewServerConnectTimeoutSeconds = 12f;

        /// <summary>
        /// Transfers the current connection to a new server. This operation is asynchronous
        /// and is typically used to migrate a client to a different server while maintaining
        /// the connection state and relevant session data.
        /// It's your responsiblity to prepare the transport for the new server.
        /// </summary>
        [ContextMenu("TransferToNewServer"), PurrContextButton]
        public async void TransferToNewServer()
        {
            if (isTranferingToNewServer)
                return;

            if (isPromotingToServer)
            {
                PurrLogger.LogError("Cannot transfer to a new server during a promotion to server. Cancel it first with CancelHostMigration().",
                    filePath: MigrationLogSource);
                return;
            }

            // Set and cleared only here, as in PromoteToServer.
            isTranferingToNewServer = true;
            bool transferred = false;
            var purrTransport = _transport as PurrTransport;
            if (purrTransport)
                purrTransport.keepRoomForTransfer = true;

            try
            {
                transferred = await TransferToNewServerAsync();
            }
            catch (Exception e)
            {
                PurrLogger.LogException(e);
            }
            finally
            {
                isTranferingToNewServer = false;
                if (purrTransport)
                    purrTransport.keepRoomForTransfer = false;
            }

            if (!transferred)
            {
                _migration.resetOnLogin = false;
                try
                {
                    await AbortHostMigrationAsync();
                }
                finally
                {
                    FinishLeavingHostMigration();
                }
            }
        }

        private async System.Threading.Tasks.Task<bool> TransferToNewServerAsync()
        {
            var run = _migration.Begin(nameof(TransferToNewServer));

            StopClientRole();
            StopServerRole();

            if (!await WaitForHostMigration(run, IsClientAndServerDisconnected))
                return false;

            StartClient();
            var connectStartedAt = Time.unscaledTimeAsDouble;

            while (true)
            {
                var nextRetryAt = Time.unscaledTimeAsDouble + TransferToNewServerConnectRetryIntervalSeconds;
                if (!await WaitForHostMigration(run, IsTransferredToNewServer, nextRetryAt))
                    return false;

                if (IsTransferredToNewServer())
                    break;

                // Connected and logging in, which an authenticator can make take a while. If the server refuses or
                // goes away this disconnects, and the next round connects again.
                if (clientState == ConnectionState.Connected)
                    continue;

                if (clientState == ConnectionState.Connecting &&
                    (_transport.isFinishingConnection ||
                     Time.unscaledTimeAsDouble - connectStartedAt < TransferToNewServerConnectTimeoutSeconds))
                    continue;

                _clientDisconnect.SetLocalRequest(true);
                _transport.StopClientInternalOnly();
                _clientBindings.cleanupPending = false;

                if (!await WaitForHostMigration(run, IsTransportClientDisconnected))
                    return false;

                _clientDisconnect.SetLocalRequest(false);
                // Also after a login that was lost again right away, or that old login would count for this connection.
                _migration.resetOnLogin = _clientModules.hasModules;
                connectStartedAt = Time.unscaledTimeAsDouble;
                _transport.StartClientInternalOnly();
            }

            _clientModules.PostTransferToNewServer();
            return !_migration.leaving;
        }

        private bool IsTransferredToNewServer()
        {
            return clientState == ConnectionState.Connected && isLocalPlayerReady;
        }

        private bool IsTransportClientDisconnected()
        {
            return _transportBinding.layer == null || _transportBinding.layer.clientState == ConnectionState.Disconnected;
        }
    }
}
