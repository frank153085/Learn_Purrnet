using UnityEngine;

namespace PurrNet
{
    public abstract class PurrMonoBehaviour : MonoBehaviour, IPurrEvents
    {
        NetworkManager _networkManager;

        protected NetworkManager manager => _networkManager;

        private bool _isSubscribedClient;
        private bool _isSubscribedServer;

        public virtual void OnEnable()
        {
            if (_networkManager || !NetworkManager.main) return;
            _networkManager = NetworkManager.main;
            _networkManager.RegisterEvents(InternalSubscribe, InternalUnsubscribe);
        }

        public virtual void OnDisable()
        {
            var owner = _networkManager;
            if (ReferenceEquals(owner, null)) return;
            owner.UnregisterEvents(InternalSubscribe, InternalUnsubscribe);
            InternalUnsubscribe(owner, false);
            InternalUnsubscribe(owner, true);
            _networkManager = null;
        }

        private void InternalSubscribe(NetworkManager manager, bool asServer)
        {
            if (asServer ? _isSubscribedServer : _isSubscribedClient) return;

            if (asServer)
                _isSubscribedServer = true;
            else _isSubscribedClient = true;
            Subscribe(manager, asServer);
        }

        private void InternalUnsubscribe(NetworkManager manager, bool asServer)
        {
            if (!(asServer ? _isSubscribedServer : _isSubscribedClient)) return;
            if (asServer)
                _isSubscribedServer = false;
            else _isSubscribedClient = false;
            Unsubscribe(manager, asServer);
        }

        public abstract void Subscribe(NetworkManager manager, bool asServer);

        public abstract void Unsubscribe(NetworkManager manager, bool asServer);
    }
}
