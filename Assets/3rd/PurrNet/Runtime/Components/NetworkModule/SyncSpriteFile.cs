using System;
using UnityEngine;

namespace PurrNet
{
    [Serializable]
    public class SyncSpriteFile : SyncFile<Sprite>
    {
        public SyncSpriteFile(bool ownerAuth = false, int maxKBPerSec = 15, bool ownerOnly = false) : base(ownerAuth, maxKBPerSec, ownerOnly) { }

        public override void FromBytes(ArraySegment<byte> bytes, ref Sprite content)
        {
            var texture = SyncTextureFile.Decode(bytes);
            if (!texture)
            {
                content = null;
                return;
            }
            try
            {
                content = Sprite.Create(texture, new Rect(0, 0, texture.width, texture.height), new Vector2(0.5f, 0.5f));
            }
            catch
            {
                UnityEngine.Object.Destroy(texture);
                throw;
            }
            if (!content) UnityEngine.Object.Destroy(texture);
        }

        protected override void ReleaseContent(Sprite content)
        {
            if (!content) return;
            var texture = content.texture;
            UnityEngine.Object.Destroy(content);
            if (texture) UnityEngine.Object.Destroy(texture);
        }
    }
}
