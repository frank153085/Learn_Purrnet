using PurrNet.Transports;

namespace PurrNet.Tests
{
    public sealed class PromotionListenProbe : LocalTransport
    {
        internal bool rejectListen;
        internal int rejectedAttempts;

        protected override void StartServerInternal()
        {
            if (rejectListen)
                rejectedAttempts++;
            else
                base.StartServerInternal();
        }
    }
}
