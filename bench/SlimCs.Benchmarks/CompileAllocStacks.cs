using System;
using System.Collections.Generic;
using System.Diagnostics.Tracing;
using System.IO;
using System.Linq;
using Microsoft.Diagnostics.NETCore.Client;
using Microsoft.Diagnostics.Tracing.Etlx;
using Microsoft.Diagnostics.Tracing.Parsers;
using Microsoft.Diagnostics.Tracing.Parsers.Clr;
using SlimCs;

/// <summary>
/// `cstacks [top] [frames] [workload]`: what the compile of the Stb script (or, with a workload name, runs of that script)
/// allocates, by type and by the SlimCs method that allocates it
/// (GC AllocationTick samples, one per ~100 KB, with their stacks: an EventPipe session on this process, read with TraceEvent).
/// The frames of List / HashSet / Dictionary / reflection are skipped up to the first SlimCs one.
/// </summary>
static class CompileAllocStacks
{
    // the bench `prof` programs (name, script, n)
    static readonly (string Name, string Src, int N)[] Programs =
    {
        ("AStar", SlimCs.Workloads.AStar.Script, 40), ("MiniJson", SlimCs.Workloads.MiniJsonBench.Script, 2000),
        ("Qoi", SlimCs.Workloads.QoiBench.Script, 256), ("Png", SlimCs.Workloads.PngBench.Script, 128), ("Stb", SlimCs.Workloads.StbBench.Script, 1),
        ("Fnv", SlimCs.Workloads.Fnv.Script, 100000), ("Sieve", SlimCs.Workloads.Sieve.Script, 2000000), ("Dict", SlimCs.Workloads.DictCount.Script, 200000),
    };

    public static void Run(int top, int frames, string? workload)
    {
        string src = SlimCs.Workloads.StbBench.Script;
        Action work = () => SlimScript.Compile<int, long>("n", src);
        if (workload == "clong") work = () => SlimScript.Compile<int, int>("n", CompileLong.Src); // (the compile of the 25-function script)
        else if (workload == "cshort") work = () => SlimScript.Compile<int, int>("n", CompileLong.Short);
        else if (workload == "cself") { var self = CompileSelf.Source(); work = () => SlimScript.Compile<int>(self); } // (src/SlimCs as one script)
        else if (workload != null)
        {
            var (name, wsrc, n) = Array.Find(Programs, p => p.Name == workload);
            if (name == null) throw new ArgumentException($"no workload {workload}: {string.Join(", ", Programs.Select(p => p.Name))}");
            var f = SlimScript.Compile<int, long>("n", wsrc);
            work = () => f(n);
        }
        work(); // warm up (type caches, extension index, JIT, first-run frames)
        var file = Path.Combine(Path.GetTempPath(), "slimcs-cstacks.nettrace");
        var providers = new[]
        {
            new EventPipeProvider("Microsoft-Windows-DotNETRuntime", EventLevel.Verbose,
                (long)(ClrTraceEventParser.Keywords.GC | ClrTraceEventParser.Keywords.Jit | ClrTraceEventParser.Keywords.Loader | ClrTraceEventParser.Keywords.Stack)),
        };
        int N = workload == "cself" ? 2 : 5;
        var client = new DiagnosticsClient(Environment.ProcessId);
        using (var session = client.StartEventPipeSession(providers, requestRundown: true))
        {
            var copy = System.Threading.Tasks.Task.Run(() => { using var fs = File.Create(file); session.EventStream.CopyTo(fs); });
            for (int i = 0; i < N; i++) work();
            session.Stop();
            copy.Wait();
        }

        var etlx = TraceLog.CreateFromEventPipeDataFile(file);
        using var log = new TraceLog(etlx);
        var byType = new Dictionary<string, long>();
        var bySite = new Dictionary<string, long>();
        long all = 0;
        foreach (var ev in log.Events)
        {
            if (!(ev is GCAllocationTickTraceData t) || t.ProcessID != Environment.ProcessId) continue;
            long bytes = t.AllocationAmount64;
            all += bytes;
            string type = t.TypeName;
            byType[type] = byType.GetValueOrDefault(type) + bytes;
            var path = new List<string>();
            for (var cs = ev.CallStack(); cs != null && path.Count < frames; cs = cs.Caller)
            {
                var m = cs.CodeAddress.FullMethodName;
                if (string.IsNullOrEmpty(m)) continue;
                if (path.Count == 0 && !m.StartsWith("SlimCs.", StringComparison.Ordinal)) continue; // runtime / collections frames
                path.Add(Short(m));
            }
            var key = $"{type}  <-  {(path.Count == 0 ? "?" : string.Join(" <- ", path))}";
            bySite[key] = bySite.GetValueOrDefault(key) + bytes;
        }
        Console.WriteLine($"sampled {all / N / 1024} KB a {(workload == null ? "compile" : "run")}");
        foreach (var kv in bySite.OrderByDescending(kv => kv.Value).Take(top))
            Console.WriteLine($"{kv.Value / N / 1024,7} KB  {100.0 * kv.Value / all,5:F1}%  {kv.Key}");
    }

    // SlimCs.Compiler.Bind(class SlimCs.Expr) -> Compiler.Bind
    static string Short(string m)
    {
        int p = m.IndexOf('(');
        if (p >= 0) m = m.Substring(0, p);
        return m.StartsWith("SlimCs.", StringComparison.Ordinal) ? m.Substring(7) : m;
    }
}
