// Callers of a method in the Deep Profile capture loaded in the Editor's Profiler: calls and total time of the samples whose
// name contains SessionState "slimcs.callee", by the name of their parent sample (and grandparent), inside the longest
// "BENCH ..." sample. docs/UNITY_PROFILER.md.
//   unity command script eval --code 'UnityEditor.SessionState.SetString("slimcs.callee", "String.op_Equality"); return 0;'
//   unity command script eval --file <abs>/tools/unityprofiler/callers.cs --timeout 900 --result-only
using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditorInternal;
string callee = UnityEditor.SessionState.GetString("slimcs.callee", "String.op_Equality");
int bestFrame = -1, bestSample = -1; float bestMs = 0;
for (int f = ProfilerDriver.firstFrameIndex; f <= ProfilerDriver.lastFrameIndex; f++)
    using (var v = ProfilerDriver.GetRawFrameDataView(f, 0))
    {
        if (!v.valid) continue;
        for (int i = 0; i < v.sampleCount; i++)
            if (v.GetSampleName(i).StartsWith("BENCH", StringComparison.Ordinal) && v.GetSampleTimeMs(i) > bestMs) { bestMs = v.GetSampleTimeMs(i); bestFrame = f; bestSample = i; }
    }
if (bestFrame < 0) return "no BENCH sample in the loaded capture";
string Short(string n) { int b = n.IndexOf('!'); n = b >= 0 ? n.Substring(b + 1) : n; return n.Replace("SlimCs::", "").Replace("System::", "").TrimStart(':'); }
var calls = new Dictionary<string, long>(); var ms = new Dictionary<string, double>();
long all = 0; double allMs = 0;
using (var v = ProfilerDriver.GetRawFrameDataView(bestFrame, 0))
{
    // pre-order samples: a stack of (sample, children left) gives each sample's ancestors
    var stack = new List<(int Id, int Left)> { (bestSample, v.GetSampleChildrenCount(bestSample)) };
    for (int i = bestSample + 1; stack.Count > 0 && i < v.sampleCount; i++)
    {
        while (stack.Count > 0 && stack[stack.Count - 1].Left == 0) stack.RemoveAt(stack.Count - 1);
        if (stack.Count == 0) break;
        var top = stack[stack.Count - 1]; stack[stack.Count - 1] = (top.Id, top.Left - 1);
        string name = v.GetSampleName(i);
        if (name.Contains(callee))
        {
            string p = stack.Count > 0 ? Short(v.GetSampleName(stack[stack.Count - 1].Id)) : "?";
            string g = stack.Count > 1 ? Short(v.GetSampleName(stack[stack.Count - 2].Id)) : "?";
            // skip the callee's own wrappers (String.Equals <- String.op_Equality): name the first caller outside them
            int k = stack.Count - 1;
            while (k > 0 && Short(v.GetSampleName(stack[k].Id)).StartsWith("String.", StringComparison.Ordinal)) k--;
            string key = Short(v.GetSampleName(stack[k].Id)) + "  <- " + (k > 0 ? Short(v.GetSampleName(stack[k - 1].Id)) : "?");
            calls[key] = calls.TryGetValue(key, out var c) ? c + 1 : 1;
            double t = v.GetSampleTimeMs(i);
            ms[key] = ms.TryGetValue(key, out var m) ? m + t : t;
            all++; allMs += t;
        }
        int kids = v.GetSampleChildrenCount(i);
        if (kids > 0) stack.Add((i, kids));
    }
}
var sb = new System.Text.StringBuilder();
sb.AppendLine($"{callee}: {all} calls, {allMs:F0} ms (deep-profiled) in BENCH {bestMs:F0} ms of frame {bestFrame}");
foreach (var kv in calls.OrderByDescending(kv => kv.Value).Take(30)) sb.AppendLine($"{kv.Value,9} calls {ms[kv.Key],8:F1} ms  {kv.Key}");
return sb.ToString();
