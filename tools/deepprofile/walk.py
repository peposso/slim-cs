"""GC allocations under one Profiler sample, by the method that made them (self bytes).

  python tools/deepprofile/walk.py <sessionId> <frame> <sampleId>

From a deep-profile capture opened with `unity command diagnostics profiler_session` (docs/PERF_NOTES.md: Editor の Deep Profile).
Follows only children that allocate; one `unity command diagnostics profiler_sample` per node (slow for big trees).
"""
import json, os, subprocess, sys, collections
P = os.path.join(os.path.dirname(__file__), "..", "..", "unity", "SlimCs.Unity")
SESSION, FRAME = sys.argv[1], sys.argv[2]
def sample(sid):
    out = subprocess.run(["unity","command","--project-path",P,"diagnostics","profiler_sample","--session",SESSION,"--frame",FRAME,"--sample-id",str(sid),"--max-children","200","--result-only"], capture_output=True, text=True, encoding="utf-8").stdout
    return json.loads(out).get("children", [])
self_gc = collections.Counter(); calls = collections.Counter()
def walk(sid, gc, name, depth, path):
    kids = [c for c in sample(sid) if c.get("gcAllocBytes", 0) > 0] if depth < 40 else []
    s = gc - sum(c["gcAllocBytes"] for c in kids)
    short = name.split("/")[-1]
    if s > 0: self_gc[(short, path[-1] if path else "")] += s
    for c in kids: walk(c["sampleId"], c["gcAllocBytes"], c["name"], depth + 1, path + [short])
root = int(sys.argv[3])
for c in sample(root):
    if c.get("gcAllocBytes", 0) > 0: walk(c["sampleId"], c["gcAllocBytes"], c["name"], 0, [])
tot = sum(self_gc.values())
print(f"total {tot} B")
for (n, parent), b in self_gc.most_common(15): print(f"{b:>9} B  {n[:70]}   <- {parent[:60]}")
