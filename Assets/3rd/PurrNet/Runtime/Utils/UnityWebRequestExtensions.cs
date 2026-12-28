#if UNITY_WEB
using System;
using System.Runtime.CompilerServices;
using UnityEngine;
using UnityEngine.Networking;

namespace PurrNet
{
    public static class UnityWebRequestExtensions
    {
        public interface IAwaiter : INotifyCompletion
        {
            bool IsCompleted { get; }
            UnityWebRequestAsyncOperation GetResult();
        }

        public struct UnityWebRequestAwaiter : IAwaiter
        {
            private UnityWebRequestAsyncOperation asyncOp;
            private Action continuation;

            public UnityWebRequestAwaiter(UnityWebRequestAsyncOperation asyncOp)
            {
                this.asyncOp = asyncOp;
                this.continuation = null;
            }

            public bool IsCompleted => asyncOp.isDone;

            public void OnCompleted(Action continuation)
            {
                this.continuation = continuation;
                asyncOp.completed += OnRequestCompleted;
            }

            private void OnRequestCompleted(AsyncOperation obj)
            {
                continuation?.Invoke();
            }

            public UnityWebRequestAsyncOperation GetResult() => asyncOp;
        }

        public static IAwaiter GetAwaiter(this UnityWebRequestAsyncOperation asyncOp)
        {
            // C# resolves a native instance method before considering this extension.
            return new UnityWebRequestAwaiter(asyncOp);
        }
    }
}

#endif
