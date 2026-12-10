"""Report repeatable graphical effect costs and allocations from RunGraphicsCheck."""
import csv
import json
import math
import statistics
import sys
from collections import defaultdict
from pathlib import Path


def percentile(rows, key):
    values = sorted(float(row[key]) for row in rows)
    return values[math.ceil(.99*len(values))-1]


def summarize(folder):
    with (folder/"effects.csv").open(encoding="utf-8-sig",newline="") as stream:
        frames=defaultdict(list)
        for row in csv.DictReader(stream):
            frames[row["effect"]].append(row)
    allocations=defaultdict(list)
    trace=folder/"effect-allocations.csv"
    if trace.exists():
        with trace.open(encoding="utf-8-sig",newline="") as stream:
            for row in csv.DictReader(stream):
                allocations[row["effect"]].append(int(row["gc_bytes"]))
    return {name:dict(frames=len(rows),instances=sum(int(row["instances"]) for row in rows),
                      effect_cpu_p99_ms=percentile(rows,"cpu_ms"),frame_p99_ms=percentile(rows,"frame_ms"),
                      frame_gc_p99_bytes=percentile(rows,"frame_alloc_bytes"),
                      direct_gc_mean_bytes=statistics.mean(allocations[name]) if allocations[name] else None)
            for name,rows in frames.items()}


if __name__=="__main__":
    root=Path(sys.argv[1])
    print(json.dumps([summarize(root/str(repeat)) for repeat in (1,2)],indent=2))
