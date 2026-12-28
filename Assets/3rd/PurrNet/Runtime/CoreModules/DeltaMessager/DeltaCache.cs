using System.Collections.Generic;

namespace PurrNet.Modules
{
    public struct DeltaMessagesList
    {
        public int nextId;
        public List<DeltaMessage> messages;
    }

    public class DeltaIDs : System.IDisposable
    {
        const int MAX_CACHE_SIZE = 8;

        readonly Dictionary<DeltaValue, List<int>> _cachedDeltas = new();

        public void Comfirm(DeltaValue key, int messageId)
        {
            if (!_cachedDeltas.TryGetValue(key, out var deltas))
            {
                deltas = new List<int>();
                _cachedDeltas[key.Duplicate()] = deltas;
            }

            int index = deltas.BinarySearch(messageId);
            if (index >= 0)
                return;

            deltas.Insert(~index, messageId);
            if (deltas.Count > MAX_CACHE_SIZE)
                deltas.RemoveAt(0);
        }

        public bool TryGetLatest(DeltaValue key, out int messageId)
        {
            bool found = _cachedDeltas.TryGetValue(key, out var ids);
            messageId = found ? ids[^1] : default;
            return found;
        }

        public void Dispose()
        {
            foreach (var key in _cachedDeltas.Keys)
                key.Dispose();
            _cachedDeltas.Clear();
        }
    }

    public class DeltaCache : System.IDisposable
    {
        const int MAX_CACHE_SIZE = 32;

        readonly Dictionary<DeltaValue, DeltaMessagesList> _cachedDeltas = new();

        private DeltaMessagesList GetOrCreate(DeltaValue key)
        {
            if (!_cachedDeltas.TryGetValue(key, out var deltas))
            {
                deltas = new DeltaMessagesList
                {
                    messages = new List<DeltaMessage>(),
                    nextId = 0
                };

                _cachedDeltas[key.Duplicate()] = deltas;
            }

            return deltas;
        }

        public int GetNextMessageId(DeltaValue key)
        {
            var deltas = GetOrCreate(key);
            int next = deltas.nextId++;
            _cachedDeltas[key] = deltas;
            return next;
        }

        /// <summary>The caller retains the input. The cache owns an independent snapshot.</summary>
        public void Cache(DeltaMessage message)
        {
            var messages = GetOrCreate(message.key).messages;
            var copy = message.Duplicate();
            if (messages.Count >= MAX_CACHE_SIZE)
            {
                messages[0].Dispose();
                messages.RemoveAt(0);
            }

            messages.Add(copy);
        }

        /// <summary>Dispose the returned message after use.</summary>
        public bool TryGetDeltaMessage(DeltaValue key, int messageId, out DeltaMessage message)
        {
            if (_cachedDeltas.TryGetValue(key, out var deltas))
            {
                for (var i = 0; i < deltas.messages.Count; i++)
                {
                    var delta = deltas.messages[i];
                    if (delta.messageId == messageId)
                    {
                        message = delta.Duplicate();
                        return true;
                    }
                }
            }

            message = default;
            return false;
        }

        public void Dispose()
        {
            foreach (var pair in _cachedDeltas)
            {
                pair.Key.Dispose();
                foreach (var message in pair.Value.messages)
                    message.Dispose();
            }
            _cachedDeltas.Clear();
        }
    }
}
