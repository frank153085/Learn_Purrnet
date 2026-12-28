using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using PurrNet.Pooling;

namespace PurrNet.Modules
{
    // Reconnect identities outlive individual transport connections. A promoted
    // client may know a peer's shared hash before it receives the cookie itself.
    [DontPack]
    internal readonly struct PlayerReconnectIndex
    {
        private readonly Dictionary<string, PlayerID> _cookieToPlayerId;
        private readonly Dictionary<PlayerID, string> _playerIdToCookie;
        private readonly Dictionary<string, PlayerID> _cookieHashToPlayerId;
        private readonly Dictionary<PlayerID, string> _playerIdToCookieHash;
        private readonly List<PlayerID> _carriedPlayers;

        public PlayerReconnectIndex(int initialCapacity)
        {
            _cookieToPlayerId = new(initialCapacity);
            _playerIdToCookie = new(initialCapacity);
            _cookieHashToPlayerId = new(initialCapacity);
            _playerIdToCookieHash = new(initialCapacity);
            _carriedPlayers = new(initialCapacity);
        }

        public IReadOnlyList<PlayerID> carriedPlayers => _carriedPlayers;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool TryGetCookie(PlayerID playerId, out string cookie) =>
            _playerIdToCookie.TryGetValue(playerId, out cookie);

        public void RegisterCookie(PlayerID playerId, string cookie)
        {
            if (cookie == null) return;
            _cookieToPlayerId.Add(cookie, playerId);
            _playerIdToCookie.Add(playerId, cookie);
        }

        public bool TryResolveCookie(string cookie, out PlayerID playerId)
        {
            if (cookie == null)
            {
                playerId = default;
                return false;
            }

            if (_cookieToPlayerId.TryGetValue(cookie, out playerId))
                return true;

            if (_cookieHashToPlayerId.Count == 0 || !_cookieHashToPlayerId.TryGetValue(HashCookie(cookie), out playerId))
                return false;

            _cookieToPlayerId[cookie] = playerId;
            _playerIdToCookie[playerId] = cookie;
            return true;
        }

        public string GetSharedHash(PlayerID playerId)
        {
            if (_playerIdToCookieHash.TryGetValue(playerId, out var hash))
                return hash;
            if (!_playerIdToCookie.TryGetValue(playerId, out var cookie))
                return null;

            hash = HashCookie(cookie);
            RememberCookieHash(playerId, hash);
            return hash;
        }

        public void PreparePromotion(PlayerID? localPlayerId, string localCookie)
        {
            if (localPlayerId.HasValue && !string.IsNullOrEmpty(localCookie))
                RememberCookieHash(localPlayerId.Value, HashCookie(localCookie));
        }

        public void BeginTransfer(IReadOnlyList<PlayerID> players, PlayerID? localPlayerId)
        {
            for (var i = 0; i < players.Count; i++)
            {
                var player = players[i];
                if (!player.isBot && !player.isServer && player != localPlayerId && !_carriedPlayers.Contains(player))
                    _carriedPlayers.Add(player);
            }

            if (localPlayerId.HasValue)
                _carriedPlayers.Remove(localPlayerId.Value);

            // The new server supplies hashes for its roster. Keep hashes only for peers still in transit.
            using (var known = DisposableList<PlayerID>.Create(_playerIdToCookieHash.Keys))
            {
                for (var i = 0; i < known.Count; i++)
                {
                    if (!_carriedPlayers.Contains(known[i]))
                        ForgetCookieHash(known[i]);
                }
            }
        }

        public void PeerJoined(PlayerID playerId, string hash)
        {
            _carriedPlayers.Remove(playerId);
            if (hash != null)
                RememberCookieHash(playerId, hash);
        }

        public void PeerLeft(PlayerID playerId)
        {
            if (_carriedPlayers.Remove(playerId))
                ForgetCookieHash(playerId);
        }

        private void RememberCookieHash(PlayerID playerId, string hash)
        {
            // A returning peer can receive a replacement cookie during a transfer.
            // Retire the old reverse mapping before publishing the new pair.
            ForgetCookieHash(playerId);
            if (_cookieHashToPlayerId.TryGetValue(hash, out var previous))
                _playerIdToCookieHash.Remove(previous);
            _playerIdToCookieHash[playerId] = hash;
            _cookieHashToPlayerId[hash] = playerId;
        }

        private void ForgetCookieHash(PlayerID playerId)
        {
            if (!_playerIdToCookieHash.TryGetValue(playerId, out var hash))
                return;

            _playerIdToCookieHash.Remove(playerId);
            // A later join may have registered this hash for a different player.
            if (_cookieHashToPlayerId.TryGetValue(hash, out var mapped) && mapped == playerId)
                _cookieHashToPlayerId.Remove(hash);
        }

        private static string HashCookie(string cookie)
        {
            using var sha = System.Security.Cryptography.SHA256.Create();
            return Convert.ToBase64String(sha.ComputeHash(System.Text.Encoding.UTF8.GetBytes(cookie)));
        }
    }
}
