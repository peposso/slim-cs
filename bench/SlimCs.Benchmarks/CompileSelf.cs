using System;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using SlimCs;

/// <summary>`cself [n]`: compiles src/SlimCs/*.cs as one script (SelfCompileTests) n times, for dotnet-trace.</summary>
static class CompileSelf
{
    public static void Run(int n)
    {
        var src = Source();
        // CPU time of the process too: wall time moves with the machine's other load, CPU time much less
        var proc = System.Diagnostics.Process.GetCurrentProcess();
        var walls = new List<double>(); var cpus = new List<double>();
        for (int i = 0; i < n; i++)
        {
            long a0 = GC.GetAllocatedBytesForCurrentThread();
            proc.Refresh(); var c0 = proc.TotalProcessorTime;
            var sw = System.Diagnostics.Stopwatch.StartNew();
            SlimScript.Compile<int>(src);
            double wall = sw.Elapsed.TotalMilliseconds;
            proc.Refresh(); double cpu = (proc.TotalProcessorTime - c0).TotalMilliseconds;
            if (i >= n / 3) { walls.Add(wall); cpus.Add(cpu); } // (after the JIT's tiers settle)
            Console.WriteLine($"Self compile {wall:F0} ms, cpu {cpu:F0} ms, {(GC.GetAllocatedBytesForCurrentThread() - a0) / 1024} KB");
            if (i == n - 1 && walls.Count > 0)
            {
                walls.Sort(); cpus.Sort();
                Console.WriteLine($"Median (last {walls.Count}) wall {walls[walls.Count / 2]:F0} ms, cpu {cpus[cpus.Count / 2]:F0} ms");
            }
        }
    }

    /// <summary>src/SlimCs/*.cs and `return 0;` (SlimScript.ShowInternalTypes set).</summary>
    public static string Source()
    {
        var dir = AppContext.BaseDirectory;
        while (!File.Exists(Path.Combine(dir, "AGENTS.md"))) dir = Path.GetDirectoryName(dir)!;
        var sb = new StringBuilder();
        foreach (var f in Directory.GetFiles(Path.Combine(dir, "src", "SlimCs"), "*.cs").OrderBy(x => x, StringComparer.Ordinal))
        {
            var t = File.ReadAllText(f).Replace("\r\n", "\n");
            sb.Append(t);
            if (!t.EndsWith("\n")) sb.Append('\n');
        }
        sb.Append("return 0;\n");
        SlimScript.ShowInternalTypes(typeof(SlimScript).Assembly);
        return sb.ToString();
    }
}
