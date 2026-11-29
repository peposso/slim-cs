// Runs Stb / AStar / Png in the open Editor, each inside a "BENCH <name>" Profiler sample (warm-up first).
// unity command script eval --file tools/deepprofile/bench_eval.cs --timeout 600   (docs/PERF_NOTES.md: Editor の Deep Profile)
using System;
using System.Linq;
using System.Reflection;
var asms = AppDomain.CurrentDomain.GetAssemblies();
Type T(string n) => asms.Select(a => a.GetType(n)).First(t => t != null);
T("SlimCs.Generated.SlimCsBindings").GetMethod("Register").Invoke(null, null);
var compile = T("SlimCs.SlimScript").GetMethods().First(m => m.Name == "Compile" && m.IsGenericMethodDefinition && m.GetGenericArguments().Length == 2 && m.GetParameters().Length == 2).MakeGenericMethod(typeof(int), typeof(long));
string Src(string t) => (string)T(t).GetField("Script").GetValue(null);
var log = new System.Text.StringBuilder();
foreach (var (name, type, n, reps) in new[] { ("Stb", "SlimCs.Workloads.StbBench", 1, 3), ("AStar", "SlimCs.Workloads.AStar", 40, 3), ("Png", "SlimCs.Workloads.PngBench", 128, 3) })
{
    var f = (Func<int, long>)compile.Invoke(null, new object[] { "n", Src(type) });
    f(n);
    UnityEngine.Profiling.Profiler.BeginSample("BENCH " + name);
    for (int i = 0; i < reps; i++) f(n);
    UnityEngine.Profiling.Profiler.EndSample();
    log.Append(name).Append(' ');
}
return log.ToString();
