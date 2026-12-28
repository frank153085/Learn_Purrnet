using System;

namespace PurrNet.Modules
{
    public struct DeltaMessage : IDisposable
    {
        public SceneID scene;
        public int messageId;
        public int? deltaWith;
        public DeltaValue key;
        public DeltaValue value;

        internal DeltaMessage Duplicate()
        {
            var copy = this;
            copy.key = key.Duplicate();
            try
            {
                copy.value = value.Duplicate();
                return copy;
            }
            catch
            {
                copy.key.Dispose();
                throw;
            }
        }

        public void Dispose()
        {
            key.Dispose();
            value.Dispose();
        }
    }
}
