namespace PurrNet.Modules
{
    public partial class NetworkTransformModule
    {
        // A held entry must leave the shared history untouched. An MTU retry in the
        // same tick can encode it again, but must not advance the history twice.
        internal static bool TryAdvanceAdaptive(NetworkTransform nt, NTUnreliableSendStream stream,
            ushort currentTick, in NTBaselineSlot baseline, bool hasAcked, bool force,
            ref NTLastAdaptiveWrite lastWrite)
        {
            ref readonly var current = ref nt.capturedState;
            if (lastWrite == null)
            {
                lastWrite = NTLastAdaptiveWrite.Rent();
                lastWrite.tick = currentTick;
                lastWrite.state = current;
                lastWrite.revision = nt.capturedRevision;
                stream.SetAdaptive(nt, lastWrite);
                return true;
            }

            var nid = nt.registration.id;
            bool breakWrite = false;
            bool brokeEarly = false;
            bool scheduledProbe = false;
            byte breakRedundancy = nt.activeStrategy?.breakRedundancy ?? NTUnreliable.BREAK_REDUNDANCY;
            int sinceLastWrite = (short)(currentTick - lastWrite.tick);
            bool resting = lastWrite.revision == nt.capturedRevision;
            bool restGate = !resting || lastWrite.restConfirmed;

            if (sinceLastWrite >= 1 && restGate)
            {
                int spacing = nt.adaptiveSendSpacing;
                int refreshInterval = lastWrite.refreshInterval >= 2 && lastWrite.refreshInterval < spacing
                    ? lastWrite.refreshInterval
                    : spacing;

                bool canSkip = sinceLastWrite < spacing &&
                               nt.CanSkipCached(lastWrite, currentTick, current);
                bool refreshDue = ((uint)currentTick + (uint)nid.GetHashCode()) %
                    (uint)refreshInterval == 0;

                // Baselines only move on anchor ticks, so an anchor must carry a resting
                // transform that has not completed yet, or a baseline that is getting old.
                bool anchorDue = NTUnreliable.IsAnchorTick(currentTick) &&
                                 (!hasAcked || resting ||
                                  (short)(currentTick - baseline.tick) >= NTUnreliable.ANCHOR_REFRESH_AGE);

                if (!force && canSkip && !refreshDue && !anchorDue &&
                    (lastWrite.redundancy == 0 || sinceLastWrite < NTUnreliable.REDUNDANCY_INTERVAL))
                    return false;

                breakWrite = !canSkip && lastWrite.redundancy == 0 &&
                             sinceLastWrite < spacing &&
                             sinceLastWrite > breakRedundancy;

                brokeEarly = !canSkip && sinceLastWrite < spacing;
                scheduledProbe = canSkip && refreshDue;
            }

            if (lastWrite.tick == currentTick)
                return true;

            lastWrite = Own(stream, nt, lastWrite);
            bool sameAsPrev = lastWrite.revision == nt.capturedRevision;
            bool restBreak = sameAsPrev && !lastWrite.restConfirmed;
            int nextSpacing = nt.adaptiveSendSpacing;

            if (brokeEarly)
            {
                int observed = (short)(currentTick - lastWrite.tick) - 1;
                lastWrite.refreshInterval = (byte)(observed < 2 ? 2 : observed > nextSpacing ? nextSpacing : observed);
            }
            else if (scheduledProbe && lastWrite.refreshInterval >= 2 && lastWrite.refreshInterval < nextSpacing)
            {
                lastWrite.refreshInterval++;
            }

            lastWrite.prevPrevTick = lastWrite.prevTick;
            lastWrite.prevPrevState = lastWrite.prevState;
            lastWrite.hasPrevPrev = lastWrite.hasPrev;

            lastWrite.prevTick = lastWrite.tick;
            lastWrite.prevState = lastWrite.state;
            lastWrite.hasPrev = true;

            lastWrite.tick = currentTick;
            lastWrite.state = current;
            lastWrite.revision = nt.capturedRevision;
            lastWrite.restConfirmed = sameAsPrev;
            lastWrite.redundancy = breakWrite || restBreak
                ? breakRedundancy
                : (byte)(lastWrite.redundancy > 0 ? lastWrite.redundancy - 1 : 0);
            return true;
        }

        // Absolute entries establish a fresh prediction history even on a same-tick retry.
        internal static void ResetAdaptiveAfterAbsolute(NetworkTransform nt, NTUnreliableSendStream stream,
            ushort currentTick, NTLastAdaptiveWrite lastWrite)
        {
            lastWrite = Own(stream, nt, lastWrite);
            lastWrite.tick = currentTick;
            lastWrite.state = nt.capturedState;
            lastWrite.revision = nt.capturedRevision;
            lastWrite.hasPrev = false;
            lastWrite.hasPrevPrev = false;
            lastWrite.restConfirmed = true;
            lastWrite.redundancy = 0;
            lastWrite.refreshInterval = 0;
        }

        internal static NTLastAdaptiveWrite Own(NTUnreliableSendStream stream, NetworkTransform nt,
            NTLastAdaptiveWrite write)
        {
            if (write.refs <= 1)
                return write;

            var owned = NTLastAdaptiveWrite.Rent();
            owned.CopyFrom(write);
            stream.SetAdaptive(nt, owned);
            return owned;
        }
    }
}
