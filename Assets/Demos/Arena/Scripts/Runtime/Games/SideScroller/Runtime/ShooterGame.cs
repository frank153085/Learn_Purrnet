using System.Linq;
using UnityEngine.SceneManagement;

namespace LearnPurrnet.Arena
{
    public enum ArenaMode : byte { Duel, Coop }

    public sealed partial class ShooterGame : IRoomGame
    {
        public const ushort Duel = 1, Coop = 2;
        public const string DuelMap = "DuelMap";
        readonly ArenaMap map;
        readonly ArenaMode mode;
        ShooterGame(ArenaMap map, ArenaMode mode) { this.map = map; this.mode = mode; }
        public string Status => map.match.currentState.phase switch
        {
            Phase.Countdown => nameof(Phase.Countdown), Phase.Playing => nameof(Phase.Playing),
            Phase.Results => nameof(Phase.Results), _ => nameof(Phase.Waiting)
        };
        public static void Register(GameRegistry registry)
        {
            Register(registry, Duel, "1v1 对战", DuelMap, ArenaMode.Duel);
            Register(registry, Coop, "双人合作", "CoopMap", ArenaMode.Coop);
        }
        static void Register(GameRegistry registry, ushort id, string name, string scene, ArenaMode mode)
        {
            registry.Add(new RoomGame(id, name, "Assets/Demos/Arena/Scenes/" + scene + ".unity", 2, 2,
                LocalPhysicsMode.Physics3D, loaded =>
                {
                    var map = loaded.GetRootGameObjects().Select(g => g.GetComponent<ArenaMap>()).FirstOrDefault(m => m);
                    if (!map || !map.match || !map.match.predictionManager || map.motors == null ||
                        map.motors.Length != 2 || map.motors.Any(m => !m || !m.predictionManager)) return null;
                    return new ShooterGame(map, mode);
                }));
        }
        public void Begin(RoundContext round)
        {
            map.round = round;
            for (int i = 0; i < map.motors.Length; i++) map.motors[i].owner = round.seats[i].Value;
#if UNITY_EDITOR || ARENA_DEV
            BindDebugger(round);
#endif
            map.match.Begin(round.room, round.generation, mode);
        }
        public bool ReturnToWaitingOnLeave(int vacantSlot)
        {
            if (mode == ArenaMode.Coop) return true;
            if (map.match.currentState.phase != Phase.Results) map.match.Forfeit(1 - vacantSlot);
            return false;
        }
    }
}
