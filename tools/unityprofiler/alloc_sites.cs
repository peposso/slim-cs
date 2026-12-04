// GC allocations under the "BENCH ..." Profiler sample of the capture loaded in the Editor's Profiler (recorded with
// GC.Alloc call stacks, no Deep Profile), summed by the SlimCs method that made them (the first SlimCs frame of each call
// stack) and by its caller. docs/UNITY_PROFILER.md.
//   unity command diagnostics profiler_session --capture <.data> --confirm true
//   unity command script eval --file <abs>/tools/unityprofiler/alloc_sites.cs --timeout 900 --result-only
// (The CLI's profiler_sample --callstacks returns 20 allocations only.)
using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor.Profiling;
using UnityEditorInternal;
const int Top = 40;
// the frame whose BENCH sample is longest
int bestFrame = -1, bestSample = -1; float bestMs = 0;
for (int f = ProfilerDriver.firstFrameIndex; f <= ProfilerDriver.lastFrameIndex; f++)
    using (var v = ProfilerDriver.GetRawFrameDataView(f, 0))
    {
        if (!v.valid) continue;
        for (int i = 0; i < v.sampleCount; i++)
            if (v.GetSampleName(i).StartsWith("BENCH", StringComparison.Ordinal) && v.GetSampleTimeMs(i) > bestMs) { bestMs = v.GetSampleTimeMs(i); bestFrame = f; bestSample = i; }
    }
if (bestFrame < 0) return "no BENCH sample in the loaded capture";
var bySite = new Dictionary<string, long>(); var byPath = new Dictionary<string, long>();
var names = new Dictionary<ulong, string>();
long all = 0, n = 0, unknown = 0;
using (var v = ProfilerDriver.GetRawFrameDataView(bestFrame, 0))
{
    // the BENCH sample's subtree: the samples after it, as many as its descendants
    int end = bestSample + 1;
    for (int left = v.GetSampleChildrenCount(bestSample); left > 0; left--, end++) left += v.GetSampleChildrenCount(end);
    int gcAlloc = v.GetMarkerId("GC.Alloc");
    var stack = new List<ulong>();
    for (int i = bestSample + 1; i < end; i++)
    {
        if (v.GetSampleMarkerId(i) != gcAlloc) continue;
        long bytes = v.GetSampleMetadataCount(i) > 0 ? v.GetSampleMetadataAsLong(i, 0) : 0;
        all += bytes; n++;
        v.GetSampleCallstack(i, stack);
        var frames = new List<string>();
        foreach (var a in stack)
        {
            if (!names.TryGetValue(a, out var m)) { var mi = v.ResolveMethodInfo(a); names[a] = m = mi.methodName ?? ""; }
            // "SlimCs.dll!SlimCs::Parser.Primary()", "SlimCs.dll!::<>c__DisplayClass331_0.<Analyze>b__0()"
            if (m.StartsWith("SlimCs.dll!", StringComparison.Ordinal)) frames.Add(m.Substring(11).Replace("SlimCs::", "").TrimStart(':'));
            if (frames.Count == 3) break;
        }
        if (frames.Count == 0) { unknown += bytes; continue; }
        bySite[frames[0]] = bySite.TryGetValue(frames[0], out var b) ? b + bytes : bytes;
        var p = string.Join(" <- ", frames);
        byPath[p] = byPath.TryGetValue(p, out var c) ? c + bytes : bytes;
    }
}
var sb = new System.Text.StringBuilder();
sb.AppendLine($"frame {bestFrame}, BENCH {bestMs:F0} ms: {n} allocations, {all / 1024} KB ({unknown / 1024} KB with no SlimCs frame)");
sb.AppendLine("-- by method (self)");
foreach (var kv in bySite.OrderByDescending(kv => kv.Value).Take(Top)) sb.AppendLine($"{kv.Value / 1024,8} KB {100.0 * kv.Value / all,5:F1}%  {kv.Key}");
sb.AppendLine("-- by method <- callers");
foreach (var kv in byPath.OrderByDescending(kv => kv.Value).Take(Top)) sb.AppendLine($"{kv.Value / 1024,8} KB {100.0 * kv.Value / all,5:F1}%  {kv.Key}");
return sb.ToString();
