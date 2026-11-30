using System;
using System.Linq;
using System.Reflection;
using SlimCs;

/// <summary>
/// `dotnet run -c Release -- chash`: a hash of the bytecode of every workload script (the `Script` fields of SlimCs.Workloads),
/// to tell whether a compiler change changed the code the benchmarks run (same hashes: a timing difference is noise).
/// </summary>
static class CodeHash
{
    public static void Run()
    {
        const BindingFlags F = BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;
        var compile = typeof(SlimScript).GetMethod("CompileProgram", F)!;
        var codeOf = typeof(ScriptProgram).GetProperty("Code", F)!;
        foreach (var t in typeof(CodeHash).Assembly.GetTypes().Where(t => t.Namespace == "SlimCs.Workloads").OrderBy(t => t.FullName))
        {
            var f = t.GetField("Script", BindingFlags.Public | BindingFlags.Static);
            if (f?.GetValue(null) is not string src) continue;
            string r;
            try
            {
                var code = (int[])codeOf.GetValue(compile.Invoke(null, new object[] { src, "n", typeof(int), typeof(long) }))!;
                long h = 17; foreach (var c in code) h = h * 31 + c;
                r = $"{code.Length} {h:x16}";
            }
            catch (TargetInvocationException e) { r = "error " + e.InnerException!.GetType().Name; }
            Console.WriteLine($"{t.Name,-24} {r}");
        }
    }
}
