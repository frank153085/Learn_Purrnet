namespace PurrNet
{
    public sealed partial class NetworkTransform
    {
        [DontPack]
        private struct ControlState
        {
            public bool isLocal { get; private set; }
            public bool ownerConnected { get; private set; }
            public bool spawned { get; private set; }

            public void Spawn(NetworkTransform nt)
            {
                Refresh(nt);
                spawned = true;
            }

            public void Despawn() => spawned = false;

            public void ChangeOwner(NetworkTransform nt, bool asServer)
            {
                ownerConnected = nt.hasConnectedOwner;
                Refresh(nt);
                AdvanceGeneration(nt);
                if (asServer)
                    nt.ResetUnreliableRecvState();
            }

            public void Disconnect(NetworkTransform nt)
            {
                ownerConnected = false;
                // On disconnect the server invalidates the old stream before taking control.
                AdvanceGeneration(nt);
                if (nt.isServer)
                    nt.ResetUnreliableRecvState();
                Refresh(nt);
            }

            private static void AdvanceGeneration(NetworkTransform nt)
            {
                nt.BumpSendGen();
                nt.registration.server?.ControllerChanged(nt);
            }

            public void Refresh(NetworkTransform nt)
            {
                bool next = nt.IsController(nt._authority.ownerAuth);
                if (next == isLocal)
                    return;

                isLocal = next;
                nt._resting = false;
                nt.InvalidateLatest();
                nt._playback.Wake();

                if (isLocal)
                {
                    nt._receive.hasLivePose = true;
                    // Anchors from an earlier ownership period cannot be used when observing again.
                    nt.ResetUnreliableRecvState();
                }
                else
                {
                    nt._send.latest.data = nt.GetCurrentTransformData();
                    nt._send.RefreshLatestFrame(nt._trs.parent, nt._channels.syncParent);
                    nt.TeleportToData(nt._send.latest.data);
                    nt.CacheCurrentPose();
                }
            }
        }
    }
}
