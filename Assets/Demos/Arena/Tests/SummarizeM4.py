"""Summarize RunM4 runs.csv files. Standard library only; timings are measured on the named build."""
import argparse
import csv
import json
import math
import statistics
from collections import defaultdict
from pathlib import Path


def read(path):
    with path.open(encoding="utf-8-sig", newline="") as stream:
        yield from csv.DictReader(stream)


def percentile(values, p=0.99):
    if not values:
        return None
    ordered = sorted(values)
    return ordered[math.ceil(len(ordered) * p) - 1]


def latency(folder, normal_only=False):
    values = []
    peers = []
    heavy_room = (folder / "room7").read_text().strip() if normal_only else None
    for path in sorted(folder.glob("ack-*.csv")):
        samples = [float(r["latency_ms"]) for r in read(path) if r["room"] != heavy_room and r.get("basis","input_sequence") in ("input_sequence","turn_revision")]
        if samples:
            peers.append({"client": path.stem, "samples": len(samples), "p99_ms": percentile(samples)})
            values.extend(samples)
    return {"clients": len(peers), "samples": len(values), "p99_ms": percentile(values), "peers": peers}


def stages(folder, worst):
    path = folder / "room-ticks.csv"
    if not path.exists():
        return {}
    sums = defaultdict(float)
    workload = defaultdict(int)
    worst_room = defaultdict(lambda: defaultdict(float))
    for row in read(path):
        room, gen, game, stage = (row[k] for k in ("room","generation","game","stage"))
        micros = float(row["microseconds"])
        sums[(room, game, stage)] += micros
        workload[(room, game, stage)] += int(row["units"])
        tick = int(row["tick"])
        if tick in worst:
            worst_room[tick][(room,gen,game,stage)] += micros
    return {"by_room": [{"room":r,"game":g,"stage":s,"ms":round(v/1000,3),"units":workload[r,g,s]}
                        for (r,g,s),v in sorted(sums.items())],
            "slowest": [{"tick":tick,"process_us":worst[tick],
                         "stages":[{"room":r,"generation":n,"game":g,"stage":s,"us":round(v,2)}
                                   for (r,n,g,s),v in sorted(worst_room[tick].items(), key=lambda p:-p[1])]}
                        for tick in worst]}


def performance(folder, series):
    server = next(read(folder / "server.csv"))
    memory = next(read(folder / "memory.csv"))
    process = sorted(((float(r["wall_us"]),int(r["tick"])) for r in read(folder / "process-ticks.csv")),reverse=True)
    frames = list(read(folder / "main-frames.csv"))
    thread_bytes = [int(r["main_alloc_bytes"]) for r in frames if int(r["main_alloc_bytes"]) >= 0]
    frame_bytes = [int(r["unity_frame_alloc_bytes"]) for r in frames if int(r.get("unity_frame_alloc_bytes",-1)) >= 0]
    # The original Mono builds had no counter self-test and always returned zero.
    if frames and "unity_frame_alloc_bytes" not in frames[0] and not any(thread_bytes):
        thread_bytes = []
    if series == "gc-profile" and not any(frame_bytes):
        raise ValueError(f"No positive Unity frame allocation samples in {folder}")
    allocations = frame_bytes or thread_bytes
    counter = "Unity GC Allocated In Frame" if frame_bytes else "GC.GetAllocatedBytesForCurrentThread" if thread_bytes else None
    answer = {"folder":str(folder),"hz":float(server["hz"]),"tick_p99_ms":float(server["p99_ms"]),
              "frames":len(frames),"frame_p99_ms":percentile([float(r["wall_ms"]) for r in frames]),
              "gc_counter":counter,"gc_sampled_frames":len(allocations),
              "gc_p99_bytes_per_frame":percentile(allocations),
              "gc_mean_bytes_per_frame":round(statistics.mean(allocations),1) if allocations else None,
              "mean_working_set_mib":round(int(memory["mean_rss_bytes"])/2**20,2),
              "peak_working_set_mib":round(int(memory["peak_sampled_rss_bytes"])/2**20,2),
              "traffic":list(read(folder/"traffic.csv")),
              "confirmations":latency(folder),"stages":stages(folder,{t:v for v,t in process[:5]})}
    scenes = list(read(folder/"scenes.csv"))
    answer["scene_max_ms"] = {event:max(float(r["async_ms"]) for r in scenes if r["event"]==event)
                              for event in sorted(set(r["event"] for r in scenes))}
    if series == "detailed" or series.startswith("heavy-"):
        answer["ordinary_rooms"] = latency(folder,True)
    if series.startswith("heavy-"):
        load=list(read(folder/"stress.csv"))
        answer["measured_load"]={k:percentile([int(r[k]) for r in load],.5) for k in ("living","in_flight")}
    if series=="storm":
        batches=defaultdict(list)
        for r in read(folder/"stress.csv"):
            batches[int(r["tick"])].append(r)
        if len(batches)!=3 or any(len({r["room"] for r in batch})!=8 or min(int(r["in_flight"]) for r in batch)<1 for batch in batches.values()):
            raise ValueError("Incomplete coordinated restart batches")
        keys={(r["room"],int(r["generation"])+1) for batch in batches.values() for r in batch}
        cutovers=[r for r in scenes if r["event"]=="SwitchReady" and (r["room"],int(r["generation"])) in keys]
        if len(cutovers)!=24: raise ValueError("Missing switch receipts")
        # Restrict peak to the three coordinated windows. Later ordinary co-op restarts are separate.
        windows=[]
        for tick,batch in sorted(batches.items()):
            members={(r["room"],int(r["generation"])+1) for r in batch}
            retired={(r["room"],int(r["generation"])) for r in batch}
            ready=[r for r in cutovers if (r["room"],int(r["generation"])) in members]
            unloaded=[r for r in scenes if r["event"]=="Unloaded" and (r["room"],int(r["generation"])) in retired]
            if len(unloaded)!=8: raise ValueError("Missing old scene unloads")
            end=max(int(r["tick"]) for r in unloaded)
            tracked=[(int(r["scenes"]),int(r["rss_bytes"])) for r in scenes if tick<=int(r["tick"])<=end]
            tracked.extend((int(r["scenes"]),int(r["rss_bytes"])) for r in frames if tick<=int(r["last_tick"])<=end)
            windows.append({"start_tick":tick,"unloaded_tick":end,"max_scenes":max(i for i,_ in tracked),
                            "peak_mib":round(max(v for _,v in tracked)/2**20,2),
                            "max_switch_ms":max(float(r["async_ms"]) for r in ready)})
        answer["storms"]=windows
    return answer


def soak(folder):
    data=list(read(folder/"soak.csv"))
    baseline=data[0]
    empty=[r for r in data if r["state"]=="empty"]
    full=[r for r in data if r["state"]=="restarted"]
    shortened = folder/"shortened.json"
    if shortened.exists():
        stop = json.loads(shortened.read_text(encoding="utf-8-sig"))
        if len(empty)!=stop["cycles"] or float(empty[-1]["elapsed_s"])!=stop["elapsed_s"]:
            raise ValueError("Shortened run does not match the verified checkpoint")
    if not ((folder/"soak-done").exists() or shortened.exists()) or len(empty)!=len(full):
        raise ValueError("Soak has no completed drain")
    for r in empty:
        for k in ("rooms","scenes","actors","rockets","round_subscriptions"):
            if r[k]!=baseline[k]: raise ValueError(f"Baseline difference in cycle {r['cycle']}: {k}")
    windows=[]
    for minute in range(10,math.ceil(float(empty[-1]["elapsed_s"])/60),10):
        rows=[r for r in empty if minute*60<=float(r["elapsed_s"])<(minute+10)*60]
        loaded=[r for r in full if minute*60<=float(r["elapsed_s"])<(minute+10)*60]
        if rows and loaded:
            windows.append({"minute":minute,"drains":len(rows),
                            "empty_mib":round(statistics.median(int(r["rss_bytes"]) for r in rows)/2**20,2),
                            "occupied_mib":round(statistics.median(int(r["rss_bytes"]) for r in loaded)/2**20,2),
                            "empty_managed_mib":round(statistics.median(int(r["managed_bytes"]) for r in rows)/2**20,2)})
    return {"folder":str(folder),"seconds":float(empty[-1]["elapsed_s"]),"cycles":len(empty),
            "shortened":shortened.exists(),"baseline":baseline,"final":empty[-1],"equal_load_windows":windows}


def main():
    cli=argparse.ArgumentParser(description=__doc__)
    cli.add_argument("manifests",type=Path,nargs="+")
    cli.add_argument("--out",required=True,type=Path)
    opts=cli.parse_args()
    result={}
    for manifest in opts.manifests:
        for run in read(manifest):
            label=run["series"]
            folders=sorted(Path(run["directory"].strip()).glob("*-rooms"))
            if not folders: raise FileNotFoundError(run["directory"])
            for folder in folders:
                key=f"{label}/{folder.name}"
                if key in result: raise ValueError("Duplicate series "+key)
                result[key]=soak(folder) if label=="soak" else performance(folder,label)
    previous = None
    for rooms in (1, 2, 4, 8):
        run = result.get(f"baseline/{rooms}-rooms")
        if not run:
            continue
        if previous:
            old_rooms, old_mib = previous
            run["additional_mib_per_room"] = round((run["mean_working_set_mib"] - old_mib) / (rooms - old_rooms), 2)
        previous = rooms, run["mean_working_set_mib"]
    reference=result.get("detailed/8-rooms")
    if reference:
        threshold=reference["ordinary_rooms"]["p99_ms"]+1000/30
        for key,run in result.items():
            if key.startswith("heavy-"):
                run["ordinary_delay_threshold_ms"]=round(threshold,3)
                run["degraded"]=(run["ordinary_rooms"]["p99_ms"]>=threshold or
                                 run["tick_p99_ms"]>1000/30 or run["hz"]<29.5)
    opts.out.write_text(json.dumps(result,ensure_ascii=False,indent=2),encoding="utf-8")


if __name__=="__main__":
    main()
