using System.Collections;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;

namespace PurrNet.Tests
{
    public sealed class AsyncDestroyLifecycleTests
    {
        [UnityTest]
        public IEnumerator OnDisableReentryAndChildRequestsShareOnePendingRoot()
        {
            var before = AsyncDestroyer.pendingCount;
            var root = new GameObject("Reentrant root");
            var child = new GameObject("Child");
            child.transform.SetParent(root.transform);
            var probe = root.AddComponent<AsyncDestroyProbe>();
            try
            {
                AsyncDestroyer.Enqueue(root, 0f);
                AsyncDestroyer.Enqueue(child, 0f);
                Assert.AreEqual(1, probe.disables);
                Assert.IsTrue(AsyncDestroyer.IsPending(root));
                Assert.AreEqual(before + 1, AsyncDestroyer.pendingCount);
                Assert.IsFalse(root.activeSelf);
                for (int i = 0; i < 12 && root; ++i)
                    yield return null;
                Assert.IsFalse(root);
                Assert.LessOrEqual(AsyncDestroyer.pendingCount, before);
            }
            finally
            {
                if (root) UnityProxy.DestroyImmediateDirectly(root);
            }
        }

        [UnityTest]
        public IEnumerator SceneUnloadRemovesUnfinishedRootInTheUnloadCallback()
        {
            var before = AsyncDestroyer.pendingCount;
            var scene = SceneManager.CreateScene(nameof(AsyncDestroyLifecycleTests));
            var root = new GameObject("Pending during scene unload");
            SceneManager.MoveGameObjectToScene(root, scene);
            for (int i = 0; i < 32; ++i)
                new GameObject("Child").transform.SetParent(root.transform);
            AsyncDestroyer.Enqueue(root, 0f);
            int remainingAtUnload = -1;
            void Capture(Scene unloaded)
            {
                if (unloaded == scene) remainingAtUnload = AsyncDestroyer.pendingCount;
            }

            SceneManager.sceneUnloaded += Capture;
            try
            {
                Assert.AreEqual(before + 1, AsyncDestroyer.pendingCount);
                yield return SceneManager.UnloadSceneAsync(scene);
                Assert.IsFalse(root);
                Assert.GreaterOrEqual(remainingAtUnload, 0);
                Assert.LessOrEqual(remainingAtUnload, before);
                Assert.IsFalse(AsyncDestroyer.IsPending(root));
            }
            finally
            {
                SceneManager.sceneUnloaded -= Capture;
                if (scene.isLoaded) SceneManager.UnloadSceneAsync(scene);
            }
        }
    }
}
