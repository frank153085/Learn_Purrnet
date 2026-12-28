using PurrNet.Packing;

namespace PurrNet
{
    public interface IRpc
    {
        /// <summary>Project the current header when enqueuing, after setting the recipient for this hop.</summary>
        UnionRPCHeader batchHeader { get; }

        public BitData rpcData { get; set; }

        PlayerID senderPlayerId { get; }

        PlayerID targetPlayerId { get; set; }

        uint GetStableHeaderHash();
    }
}
