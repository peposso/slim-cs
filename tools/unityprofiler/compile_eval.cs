// Compiles Stb (Compile<int, long>) and the same script through Parse (an inferred result) in the open Editor, inside
// "BENCH compile" Profiler samples (warm-up first): the compiler's own time by method under Deep Profile.
// unity command script eval --file tools/unityprofiler/compile_eval.cs --timeout 600   (docs/UNITY_PROFILER.md)
using System;
using System.Linq;
var asms = AppDomain.CurrentDomain.GetAssemblies();
Type T(string n) => asms.Select(a => a.GetType(n)).First(t => t != null);
T("SlimCs.Generated.SlimCsBindings").GetMethod("Register").Invoke(null, null);
var compile = T("SlimCs.SlimScript").GetMethods().First(m => m.Name == "Compile" && m.IsGenericMethodDefinition && m.GetGenericArguments().Length == 2 && m.GetParameters().Length == 2).MakeGenericMethod(typeof(int), typeof(long));
var src = (string)T("SlimCs.Workloads.StbBench").GetField("Script").GetValue(null);
compile.Invoke(null, new object[] { "n", src }); // warm-up
var sw = System.Diagnostics.Stopwatch.StartNew();
UnityEngine.Profiling.Profiler.BeginSample("BENCH compile");
int reps = UnityEditor.SessionState.GetInt("slimcs.reps", 3); // (run.ps1 -Mode deep: 1)
for (int i = 0; i < reps; i++) compile.Invoke(null, new object[] { "n", src });
UnityEngine.Profiling.Profiler.EndSample();
// the Profiler stops on the next frame (run.ps1 started it): the Editor runs thousands of frames a second while it waits for
// the next command, and the Profiler keeps the last 2000 only, so this frame stays the last one recorded
UnityEditor.EditorApplication.delayCall += () => UnityEditorInternal.ProfilerDriver.enabled = false;
return $"Stb compile x{reps} {sw.ElapsedMilliseconds} ms";
