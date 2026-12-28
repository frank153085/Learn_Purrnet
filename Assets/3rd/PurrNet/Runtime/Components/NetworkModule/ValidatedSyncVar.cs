using System;
using System.Collections.Generic;
using PurrNet.Packing;
using PurrNet.Transports;
using UnityEngine;

namespace PurrNet
{
    [Serializable]
    public class ValidatedSyncVar<T> : NetworkModule
    {
        private SyncVar<T> _authoritative;

        public delegate bool ServerValidationHandler(T oldValue, T newValue);
        public delegate void ValidationFailedHandler(T failedValue, T authoritativeValue);

        private List<ServerValidationHandler> _serverValidators;

        public event ServerValidationHandler serverValidation
        {
            add
            {
                if (value == null)
                    return;

                _serverValidators ??= new List<ServerValidationHandler>(1);
                _serverValidators.Add(value);
            }
            remove
            {
                if (_serverValidators == null || value == null)
                    return;

                for (int i = _serverValidators.Count - 1; i >= 0; i--)
                {
                    if (_serverValidators[i] != value)
                        continue;

                    _serverValidators.RemoveAt(i);
                    return;
                }
            }
        }

        public event ValidationFailedHandler onValidationFail;


        public delegate void OnChangeDelegate(T newValue, bool serverValidated);
        public event OnChangeDelegate onChanged;

        public delegate void OnChangeWithOldDelegate(T oldValue, T newValue, bool serverValidated);
        public event OnChangeWithOldDelegate onChangedWithOld;

        private readonly T _initialValue;
        private T _display;
        private uint _nextPacketId;
        private uint _lastAppliedServerId;
        private uint _pendingId;
        private bool _hasPending;

        public static implicit operator T(ValidatedSyncVar<T> syncVar) => syncVar._display;

        public ValidatedSyncVar(T initialValue = default)
        {
            _authoritative = new SyncVar<T>(initialValue, 0f, false);
            _initialValue = initialValue;
            _display = initialValue;
        }

        public T value
        {
            get => _display;
            set
            {
                if (!isServer && !isOwner)
                    return;

                var old = _display;
                if ((old == null && value == null) || (old != null && old.Equals(value)))
                    return;

                if (isServer)
                {
                    ServerValidateAndApply(value);
                    return;
                }

                if (!owner.HasValue)
                    return;

                _display = value;
                var packetId = ++_nextPacketId;
                _pendingId = packetId;
                _hasPending = true;
                TriggerEvents(old, _display, false);

                // A listener can write another value or release ownership synchronously.
                if (!IsPending(packetId)) return;
                using var pack = BitPackerPool.Get();
                Packer<T>.Write(pack, value);
                SubmitCandidate(packetId, pack);
            }
        }

        public override void OnPoolReset()
        {
            _authoritative.onChangedWithOld -= OnAuthoritativeChanged;
            _display = _initialValue;
            onChanged = null;
            onChangedWithOld = null;
            _serverValidators?.Clear();
            onValidationFail = null;
            _nextPacketId = 0;
            _lastAppliedServerId = 0;
            _pendingId = 0;
            _hasPending = false;
        }

        public override void OnEarlySpawn() => BindAuthoritative();

        private void BindAuthoritative()
        {
            _authoritative.onChangedWithOld -= OnAuthoritativeChanged;
            if (!isServer)
                _authoritative.onChangedWithOld += OnAuthoritativeChanged;
        }

        public override void OnDespawned()
        {
            _authoritative.onChangedWithOld -= OnAuthoritativeChanged;
            _hasPending = false;
            _lastAppliedServerId = 0;
            _display = _authoritative.value;
        }

        public override void OnOwnerChanged(PlayerID? oldOwner, PlayerID? newOwner, bool isSpawnEvent, bool asServer)
        {
            BindAuthoritative();
            if (oldOwner == newOwner) return;
            // A new owner has its own counter. Keep our outgoing counter monotonic if we regain ownership.
            _lastAppliedServerId = 0;
            if (!_hasPending) return;
            _hasPending = false;
            OnAuthoritativeChanged(_display, _authoritative.value);
        }

        internal bool IsPending(uint packetId) => _hasPending && _pendingId == packetId;

        private void OnAuthoritativeChanged(T oldAuth, T newAuth)
        {
            if (isOwner && _hasPending) return;
            var old = _display;
            if ((old == null && newAuth == null) || (old != null && old.Equals(newAuth)))
                return;
            _display = newAuth;
            TriggerEvents(old, _display, true);
        }

        private void TriggerEvents(T oldValue, T newValue, bool serverValidated)
        {
            try { onChanged?.Invoke(newValue, serverValidated); } catch (Exception e) { Debug.LogException(e); }
            try { onChangedWithOld?.Invoke(oldValue, newValue, serverValidated); } catch (Exception e) { Debug.LogException(e); }
        }

        private void ApplyAuthoritative(T oldValue, T newValue)
        {
            _authoritative.value = newValue;
            _display = newValue;
            TriggerEvents(oldValue, newValue, true);
        }

        private bool RunServerValidators(T oldValue, T newValue)
        {
            if (_serverValidators == null)
                return true;

            for (int i = 0; i < _serverValidators.Count; i++)
            {
                if (!_serverValidators[i].Invoke(oldValue, newValue))
                    return false;
            }

            return true;
        }

        private void ServerValidateAndApply(T proposed)
        {
            var current = _authoritative.value;
            if (!RunServerValidators(current, proposed))
            {
                var oldDisplay = _display;
                _display = current;
                if (!Equals(oldDisplay, _display)) TriggerEvents(oldDisplay, _display, true);
                onValidationFail?.Invoke(proposed, current);
                return;
            }

            var previousDisplay = _display;
            _display = proposed;
            TriggerEvents(previousDisplay, proposed, false);
            ApplyAuthoritative(previousDisplay, proposed);
        }

        [ServerRpc(Channel.ReliableOrdered, requireOwnership: false)]
        private void SubmitCandidate(PackedUInt packetId, BitPacker candidate, RPCInfo info = default)
        {
            using (candidate)
            {
                var sender = info.sender;
                if (!isServer) return;
                if (!owner.HasValue || sender != owner.Value)
                {
                    using var rejNoCtrl = BitPackerPool.Get();
                    var current = _authoritative.value;
                    Packer<T>.Write(rejNoCtrl, current);
                    T failedNoCtrl = default;
                    Packer<T>.Write(rejNoCtrl, failedNoCtrl);
                    RejectOwner(sender, packetId, rejNoCtrl);
                    return;
                }

                if (packetId <= _lastAppliedServerId) return;
                _lastAppliedServerId = packetId;
                T proposed = default;
                Packer<T>.Read(candidate, ref proposed);
                var currentAuth = _authoritative.value;

                if (!RunServerValidators(currentAuth, proposed))
                {
                    using var rej = BitPackerPool.Get();
                    Packer<T>.Write(rej, currentAuth);
                    Packer<T>.Write(rej, proposed);
                    RejectOwner(sender, packetId, rej);
                    return;
                }

                ApplyAuthoritative(currentAuth, proposed);

                using var ack = BitPackerPool.Get();
                Packer<T>.Write(ack, currentAuth);
                Packer<T>.Write(ack, proposed);
                AcceptOwner(sender, packetId, ack);
            }
        }

        [TargetRpc(Channel.ReliableOrdered)]
        private void AcceptOwner(PlayerID target, PackedUInt packetId, BitPacker payload)
        {
            using (payload)
            {
                if (isServer || !isOwner || !IsPending(packetId)) return;

                T old = default;
                T v = default;
                Packer<T>.Read(payload, ref old);
                Packer<T>.Read(payload, ref v);
                ResolveOwner(packetId, true, v, old);
            }
        }

        [TargetRpc(Channel.ReliableOrdered)]
        private void RejectOwner(PlayerID target, PackedUInt packetId, BitPacker payload)
        {
            using (payload)
            {
                if (isServer || !isOwner || !IsPending(packetId)) return;

                T authoritativeNow = default;
                T failed = default;
                Packer<T>.Read(payload, ref authoritativeNow);
                Packer<T>.Read(payload, ref failed);

                ResolveOwner(packetId, false, authoritativeNow, failed);
            }
        }

        internal void ResolveOwner(uint packetId, bool accepted, T authoritative, T previousOrFailed)
        {
            if (!IsPending(packetId)) return;
            var old = accepted ? previousOrFailed : _display;
            _display = authoritative;
            _hasPending = false;
            TriggerEvents(old, authoritative, true);
            if (!accepted) onValidationFail?.Invoke(previousOrFailed, authoritative);
        }
    }
}
