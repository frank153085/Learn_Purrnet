using UnityEngine;

namespace PurrNet.Tests
{
    public sealed class PoolReturnProbe : MonoBehaviour
    {
        internal System.Action disabled;

        private void OnDisable() => disabled?.Invoke();
    }
}
