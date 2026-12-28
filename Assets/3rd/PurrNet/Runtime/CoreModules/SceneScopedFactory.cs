using System;
using System.Collections.Generic;
using System.Runtime.ExceptionServices;

namespace PurrNet.Modules
{
    [PackerDependencies]
    public abstract class SceneScopedFactory<T> : INetworkModule where T : INetworkModule
    {
        protected readonly ScenesModule scenes;

        protected readonly List<T> modules = new();
        readonly Dictionary<SceneID, T> _modules = new();

        protected bool asServer;
        private bool _enabled;

        protected SceneScopedFactory(ScenesModule scenes)
        {
            this.scenes = scenes;
        }

        public void Enable(bool asServer)
        {
            if (_enabled)
                return;
            _enabled = true;
            this.asServer = asServer;
            scenes.onPreSceneLoaded += OnPreSceneLoaded;
            scenes.onSceneUnloaded += OnSceneUnloaded;
            try
            {
                var allScenes = scenes.sceneStates;
                foreach (var id in new List<SceneID>(allScenes.Keys))
                {
                    if (!_enabled)
                        break;
                    if (allScenes.TryGetValue(id, out var sceneState) && sceneState.scene.isLoaded)
                        OnPreSceneLoaded(id, asServer);
                }
            }
            catch (Exception startup)
            {
                // Undo subscriptions and any scenes that started before the failure.
                try { Disable(asServer); }
                catch (Exception rollback) { throw new AggregateException(startup, rollback); }
                throw;
            }
        }

        public void Disable(bool asServer)
        {
            if (!_enabled)
                return;
            _enabled = false;
            scenes.onPreSceneLoaded -= OnPreSceneLoaded;
            scenes.onSceneUnloaded -= OnSceneUnloaded;
            var retiring = modules.ToArray();
            modules.Clear();
            _modules.Clear();
            List<Exception> errors = null;
            foreach (var module in retiring)
            {
                try { module.Disable(asServer); }
                catch (Exception error) { (errors ??= new List<Exception>()).Add(error); }
            }
            if (errors == null)
                return;
            if (errors.Count == 1)
                ExceptionDispatchInfo.Capture(errors[0]).Throw();
            throw new AggregateException(errors);
        }

        protected abstract T CreateModule(SceneID scene, bool asServer);

        private void OnPreSceneLoaded(SceneID scene, bool asServer)
        {
            if (!_enabled || _modules.ContainsKey(scene))
                return;

            var module = CreateModule(scene, asServer);

            modules.Add(module);
            _modules.Add(scene, module);
            try
            {
                module.Enable(asServer);
            }
            catch (Exception startup)
            {
                if (_modules.TryGetValue(scene, out var current) && EqualityComparer<T>.Default.Equals(current, module))
                {
                    modules.Remove(module);
                    _modules.Remove(scene);
                    try { module.Disable(asServer); }
                    catch (Exception rollback) { throw new AggregateException(startup, rollback); }
                }
                throw;
            }
        }

        private void OnSceneUnloaded(SceneID scene, bool asServer)
        {
            if (!_modules.Remove(scene, out var module))
                return;
            modules.Remove(module);
            module.Disable(asServer);
        }

        public bool TryGetModule(SceneID sceneId, out T module)
        {
            return _modules.TryGetValue(sceneId, out module);
        }
    }
}
