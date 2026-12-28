using System;
using UnityEngine;

namespace PurrNet
{
    [Serializable]
    public class SyncTextureFile : SyncFile<Texture2D>
    {
        public SyncTextureFile(bool ownerAuth = false, int maxKBPerSec = 15, bool ownerOnly = false) : base(ownerAuth, maxKBPerSec, ownerOnly) { }

        public override void FromBytes(ArraySegment<byte> bytes, ref Texture2D content)
        {
            content = Decode(bytes);
        }

        internal static Texture2D Decode(ArraySegment<byte> bytes)
        {
            if (bytes.Count == 0) return null;
            var image = bytes.Count == bytes.Array.Length ? bytes.Array : bytes.ToArray();
            var texture = new Texture2D(1, 1);
            try
            {
                if (texture.LoadImage(image)) return texture;
            }
            catch
            {
                UnityEngine.Object.Destroy(texture);
                throw;
            }
            UnityEngine.Object.Destroy(texture);
            return null;
        }

        protected override void ReleaseContent(Texture2D content)
        {
            if (content) UnityEngine.Object.Destroy(content);
        }
    }
}
