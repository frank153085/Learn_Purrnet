"""Compare three matched pairs of eight-room heavy runs (standard library only)."""
import argparse
import csv
import json
import math
import statistics
from pathlib import Path


def rows(path):
    with path.open(encoding="utf-8-sig", newline="") as stream:
        yield from csv.DictReader(stream)


def p99(values):
    return sorted(values)[math.ceil(len(values) * .99) - 1]


def measure(folder):
    heavy = (folder / "room7").read_text().strip()
    totals = {}
    for row in rows(folder / "room-ticks.csv"):
        if row["room"] != heavy:
            continue
        stage = row["stage"]
        cost = totals.setdefault(stage, [0.0, 0, 0])
        cost[0] += float(row["microseconds"]) / 1000
        cost[1] += int(row["units"])
        cost[2] += int(row["calls"])
    packed = {key: totals[key] for key in ("PackEnemies", "PackRockets", "PackEffects")}
    if any(entry[1] <= 0 or entry[2] <= 0 for entry in packed.values()):
        raise ValueError(f"Missing serializer activity in {folder}")
    latency, feedback = [], {"local_muzzle": [], "authoritative_hit": []}
    for log in folder.glob("ack-*.csv"):
        for row in rows(log):
            if row["basis"] == "input_sequence" and row["room"] != heavy:
                latency.append(float(row["latency_ms"]))
            if row["basis"] in feedback:
                feedback[row["basis"]].append(float(row["latency_ms"]))
    traffic = list(rows(folder / "traffic.csv"))
    if len(traffic) != 16:
        raise ValueError("Expected sixteen connections")
    coverage = list(next(rows(f)) for f in folder.glob("coverage-*.csv"))
    if len(coverage) != 16:
        raise ValueError("Missing client coverage files")
    server = next(rows(folder / "server.csv"))
    return dict(directory=str(folder), hz=float(server["hz"]), tick_p99_ms=float(server["p99_ms"]),
                heavy=heavy, snapshot_ms=totals["SnapshotPrepare"][0], writers=packed,
                normal_input_p99=p99(latency), normal_matches=len(latency),
                feedback_p99={k:p99(v) if v else None for k,v in feedback.items()},
                coverage={k:sum(int(r[k]) for r in coverage) for k in coverage[0]},
                rx=sorted(float(r["client_rx_bytes_per_sec"]) for r in traffic),
                tx=sorted(float(r["client_tx_bytes_per_sec"]) for r in traffic),
                cleared=sum(int((folder / f"passed{i}").read_text())>0 for i in range(16)))


def compare(before, after):
    a = [r["snapshot_ms"] for r in before]
    b = [r["snapshot_ms"] for r in after]
    gains = [old-new for old,new in zip(a,b)]
    results = dict(two_pairs_improved=sum(g>0 for g in gains)>=2,
                   median_gain_exceeds_baseline_range=statistics.median(gains)>max(a)-min(a),
                   normal_latency=statistics.median(r["normal_input_p99"] for r in after)
                                  <=max(r["normal_input_p99"] for r in before),
                   traffic=all(statistics.median(r[k][i] for r in after)<=max(r[k][i] for r in before)
                               for i in range(16) for k in ("rx","tx")),
                   tick_and_clears=all(r["hz"]>=29.5 and r["tick_p99_ms"]<=1000/30 and r["cleared"]==16
                                       for r in before+after))
    return dict(baseline_range_ms=max(a)-min(a),paired_gain_ms=gains,
                median_gain_ms=statistics.median(gains),checks=results,retain=all(results.values()))


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--baseline", nargs=3, type=Path, required=True)
    parser.add_argument("--candidate", nargs=3, type=Path, required=True)
    args = parser.parse_args()
    before, after = ([measure(p) for p in group] for group in (args.baseline,args.candidate))
    print(json.dumps(dict(baseline=before,candidate=after,decision=compare(before,after)),indent=2))
