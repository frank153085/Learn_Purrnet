#if ARENA_SMOKE
using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace LearnPurrnet.Arena.Tests
{
    public struct FaultCommand : PurrNet.Packing.IPackedAuto, IRoomCommand
    {
        public int room, generation;
        public int Room => room;
        public int Generation => generation;
    }

    public sealed partial class RoomLimitsProbe
    {
        IEnumerator CheckServer()
        {
            var host = lobby.GetComponent<ArenaServer>();
            yield return new WaitUntil(() => Has("seats-full") && Has("connection-full") && host.LoadingScenes == 0);
            int first = Room("duel0"), second = Room("duel1");
            var map = FindObjectsByType<ArenaMap>(FindObjectsSortMode.None).First(m => m.match.currentState.room == first);
            DuelTradeCheck.Run(map);
            yield return DuelTradeCheck.FireInServerTick(map);
            yield return new WaitUntil(() => Has("trade-view0") && Has("trade-view2"));
            Mark("duel-trades", "real server tick and two confirmed draw views; mirrored trade and one-sided replay cases");
            var a = host.FindRound(first);
            var b = host.FindRound(second);
            var ownerA = a.seats[0].Value;
            var ownerB = b.seats[0].Value;
            if (!host.TryRestart(ownerA, first, 1) || !host.TryRestart(ownerB, second, 1) ||
                host.TryRestart(ownerB, second, 1) || host.LoadingScenes != 1 || host.QueuedScenes != 1)
                throw new InvalidOperationException("Invalid restart admission or duplicate restart");
            while (!Enumerable.Range(0, 4).All(i => Has("restarted" + i)))
            {
                if (host.LoadingScenes > 1) throw new InvalidOperationException("Concurrent load limit exceeded");
                yield return null;
            }
            if (a.Active || b.Active) throw new InvalidOperationException("Queued restart retained its previous round");
            a = host.FindRound(first);
            b = host.FindRound(second);
            bool cleaned = false, progressed = false;
            a.Closing += () => throw new InvalidOperationException("QA cleanup fault");
            a.Closing += () => cleaned = true;
            a.Listen<FaultCommand>((slot, sender, command) => throw new InvalidOperationException("QA command fault"));
            Mark("fault-bound");
            b.Schedule(0, () => progressed = true);
            yield return new WaitUntil(() => host.RoomCount == 1 && SceneManager.sceneCount == 2);
            if (a.Active || !b.Active || !cleaned || !progressed || host.FindRound(first) != null)
                throw new InvalidOperationException("Room fault was not isolated");
            var submitted = new HashSet<int>();
            void OnScene(int room, int generation, ushort game, string stage, double age)
            {
                if (stage == "LoadBegin") submitted.Add(room);
            }
            RoomTiming.SceneEvent += OnScene;
            Mark("fault-clean");
            yield return new WaitUntil(() => Has("continued1") && Has("continued3") && Has("slot-reused") &&
                host.RoomCount == 0 && host.LoadingScenes == 0 && host.QueuedScenes == 0 && SceneManager.sceneCount == 1);
            if (RoundContext.ActiveCommandHandlers != 0) throw new InvalidOperationException("Leaked round subscriptions");
            RoomTiming.SceneEvent -= OnScene;
            if (submitted.Contains(Room("cancelled-load"))) throw new InvalidOperationException("Cancelled scene was submitted");
            Mark("limits-clean", "rooms=0 scenes=1 loading=0 queued=0 roundSubscriptions=0");
        }
    }
}
#endif
