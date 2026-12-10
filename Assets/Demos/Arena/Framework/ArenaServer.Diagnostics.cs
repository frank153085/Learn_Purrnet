using System;
using System.Linq;
using PurrNet;
using UnityEngine;

namespace LearnPurrnet.Arena
{
    public sealed partial class ArenaServer
    {
#if UNITY_EDITOR || ARENA_DEV
        string failureFolder;
        bool checkedArgs, archived;
        double nextPoll;
        readonly System.Collections.Generic.HashSet<RoundContext> armed = new();

        void PollFailureCapture()
        {
            if (!checkedArgs)
            {
                checkedArgs = true;
                var args = Environment.GetCommandLineArgs();
                int i = Array.IndexOf(args, "-arena-archive-failures");
                if (i >= 0 && i + 1 < args.Length) failureFolder = args[i + 1];
            }
            if (failureFolder == null || archived || Time.unscaledTimeAsDouble < nextPoll) return;
            nextPoll = Time.unscaledTimeAsDouble + .5;
            bool flush = System.IO.File.Exists(System.IO.Path.Combine(failureFolder, "capture-failure"));
            foreach (var room in rooms.Values)
            {
                var round = room.live.Round;
                if (round == null || !round.Active || room.live.Game is not IGameDebugControl game) continue;
                try
                {
                    if (armed.Add(round))
                    {
                        round.Closing += () => armed.Remove(round);
                        if (!game.Recording) game.Execute(DebugAction.Record);
                    }
                    if (flush && game.Recording)
                        Debug.Log("Failure capture " + game.Execute(DebugAction.Export));
                }
                catch (Exception error) { Debug.LogWarning($"Arena capture room={room.number} generation={room.generation}: {error}"); }
            }
            if (flush)
            {
                archived = true;
                System.IO.File.WriteAllText(System.IO.Path.Combine(failureFolder, "capture-finished"), "ok");
            }
        }
#endif
        // Shared by the local editor and the authenticated network entry point.
        public int[] DebugRoomNumbers() => DevelopmentRoom ? rooms.Keys.OrderBy(id => id).ToArray() : Array.Empty<int>();

        public RoomDebugInfo InspectLocal(int number, int generation = 0, int revision = 0, DebugAction action = DebugAction.Inspect)
        {
            if (!DevelopmentRoom || !rooms.TryGetValue(number, out var room)) return default;
            return Diagnose(room, generation, revision, action, true);
        }

        void DebugRequest(PlayerID sender, RoomDebugRequest request, bool server)
        {
            var reply = new RoomDebugInfo { result = "unavailable" };
            if (server && DevelopmentRoom && membership.TryGetValue(sender, out var room) &&
                room.number == request.room && room.generation == request.generation)
                reply = Diagnose(room, request.generation, request.revision, request.action, sender == room.creator);
            net.Send(sender, reply);
        }

        RoomDebugInfo Diagnose(Room room, int generation, int revision, DebugAction action, bool owner)
        {
            var game = room.live.Game as IGameInspection;
            var control = game as IGameDebugControl;
            bool allowed = owner && room.Stage == RoomStage.Running && room.next == null && control != null;
            string result = "";
            if (action != DebugAction.Inspect)
            {
                if (!allowed || generation != room.generation || revision != room.debugRevision)
                    result = "rejected";
                else
                {
                    try { result = control.Execute(action); }
                    catch (Exception e) { result = e.Message; Debug.LogException(e); }
                    room.debugRevision++;
                }
            }
            return new RoomDebugInfo {
                room = room.number, generation = room.generation, revision = room.debugRevision,
                map = room.game.scenePath, stage = room.next != null ? "Switching" : room.Stage.ToString(),
                seats = string.Join("  ", Enumerable.Range(0, room.seats.Capacity).Select(i =>
                    $"[{i}] {room.seats[i]?.ToString() ?? "—"} {room.live.LoadState(room.seats[i])}")),
                networkTick = net.tickModule.localTick, gameTick = control?.GameTick ?? 0,
                details = game?.Describe(), supported = control != null, paused = control?.Paused ?? false,
                recording = control?.Recording ?? false, mayControl = allowed, result = result
            };
        }
    }
}
