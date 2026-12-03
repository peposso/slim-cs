using System;
using System.IO;
using System.Linq;
using System.Text;
using SlimCs;

/// <summary>`cself [n]`: compiles src/SlimCs/*.cs as one script (SelfCompileTests) n times, for dotnet-trace.</summary>
static class CompileSelf
{
    public static void Run(int n)
    {
        var src = Source();
        for (int i = 0; i < n; i++)
        {
            long a0 = GC.GetAllocatedBytesForCurrentThread();
            var sw = System.Diagnostics.Stopwatch.StartNew();
            SlimScript.Compile<int>(src);
            Console.WriteLine($"Self compile {sw.Elapsed.TotalMilliseconds:F0} ms, {(GC.GetAllocatedBytesForCurrentThread() - a0) / 1024} KB");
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
