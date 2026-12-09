using System.Linq;
using PurrNet;
using PurrNet.Packing;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace LearnPurrnet.Arena.Tokens
{
    public struct TokenRequest : IPackedAuto
    {
        public int room, generation, revision, take;
        public bool read;
    }

    public struct TokenState : IPackedAuto
    {
        public int room, generation, revision, remaining, turn, winner;
    }

    public sealed class TokenTable : MonoBehaviour, IRoomGame, IGameInspection
    {
        public const ushort GameId = 101;
        public const string Path = "Assets/Arena/Games/TakeTokens/TokenTable.unity";
        RoundContext round;
        TokenState state;
        public string Describe() => $"Turn {state.revision + 1}   seat {state.turn}   remaining {state.remaining}";
        public string Status => state.winner >= 0 ? "已结束" : "进行中";
        public static TokenTable Find(Scene scene) =>
            scene.GetRootGameObjects().Select(root => root.GetComponent<TokenTable>()).FirstOrDefault(table => table);
        public static void Register(GameRegistry games) =>
            games.Add(new RoomGame(GameId, "三人取筹码", Path, 3, 3, LocalPhysicsMode.None, scene => Find(scene)));

        public void Begin(RoundContext context)
        {
            round = context;
            state = new TokenState { room = round.room, generation = round.generation, remaining = 9, winner = -1 };
            round.Subscribe<TokenRequest>(Receive);
            round.Closing += Unbind;
        }
        public bool ReturnToWaitingOnLeave(int vacantSlot) => true;

        void Unbind()
        {
            round = null;
        }

        void Receive(PlayerID sender, TokenRequest request, bool server)
        {
            if (round == null || request.room != round.room || request.generation != round.generation) return;
            long started = RoomTiming.Start();
            try { HandleTurn(sender, request); }
            finally { RoomTiming.End(round.room, round.generation, GameId, "TurnRequest", started); }
        }

        void HandleTurn(PlayerID sender, TokenRequest request)
        {
            int slot = round.seats.Find(sender);
            if (slot < 0) return;
            if (request.read)
            {
                round.network.Send(sender, state);
                return;
            }
            if (state.winner >= 0 || slot != state.turn || request.revision != state.revision ||
                request.take < 1 || request.take > 2 || request.take > state.remaining) return;
            state.remaining -= request.take;
            state.revision++;
            if (state.remaining == 0) state.winner = slot;
            else state.turn = (slot + 1) % round.seats.Capacity;
            for (int i = 0; i < round.seats.Capacity; i++)
                if (round.seats[i] is PlayerID player) round.network.Send(player, state);
        }
    }
}
