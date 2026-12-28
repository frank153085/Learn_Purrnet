using UnityEngine;

namespace PurrNet.Tests
{
    public sealed class AsyncDestroyProbe : MonoBehaviour
    {
        public int disables;

        private void OnDisable()
        {
            disables++;
            AsyncDestroyer.Enqueue(gameObject, 0f);
        }
    }
}
