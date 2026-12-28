using System;
using System.Collections.Generic;
using PurrNet.Logging;
using PurrNet.Packing;

namespace PurrNet.Modules
{
    public sealed partial class RPCBatch
    {
        private struct LocalBatch
        {
            public Size count;
            public BitData payload;
        }

        private struct LocalDeliveryQueue
        {
            private List<LocalBatch> _pending;
            private List<LocalBatch> _delivering;
            private bool _inProgress;

            public bool hasPending => _pending.Count > 0;

            public static LocalDeliveryQueue Create() => new LocalDeliveryQueue
            {
                _pending = new List<LocalBatch>(),
                _delivering = new List<LocalBatch>()
            };

            public void Enqueue(Size count, BitData payload)
            {
                // The pending buffer is reused right after this call, so the local copy owns its bits.
                var copy = payload.Duplicate();
                copy.packer?.ResetMode(true);
                _pending.Add(new LocalBatch { count = count, payload = copy });
            }

            public void ClearPending()
            {
                // Clear may run from a callback. The current delivery still owns its batch.
                for (int i = 0; i < _pending.Count; i++)
                    _pending[i].payload.Dispose();
                _pending.Clear();
            }

            public void Drain(RPCBatch owner)
            {
                // A delivered RPC may flush again (a despawn, say); the outer loop picks up what it adds.
                if (_inProgress)
                    return;

                _inProgress = true;
                try
                {
                    while (_pending.Count > 0)
                    {
                        uint version = owner._clearVersion;
                        _delivering.AddRange(_pending);
                        _pending.Clear();

                        for (int i = 0; i < _delivering.Count; i++)
                        {
                            var local = _delivering[i];
                            try
                            {
                                // The current callback can change sessions and flush new work.
                                // Retire the rest of the old snapshot, still releasing every copy.
                                if (version == owner._clearVersion)
                                    owner.deliverLocally?.Invoke(local.count, local.payload, owner._sendAsImmediate);
                            }
                            catch (Exception e)
                            {
                                PurrLogger.LogException(e);
                            }
                            finally
                            {
                                local.payload.Dispose();
                            }
                        }

                        _delivering.Clear();
                    }
                }
                finally
                {
                    _inProgress = false;
                }
            }
        }
    }
}
