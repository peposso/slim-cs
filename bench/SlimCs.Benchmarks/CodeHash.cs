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
                // the workloads' signatures (n -> long, n -> double: NBody, step -> long: MiniRay)
                object? prog = null; TargetInvocationException? first = null;
                foreach (var (arg, res) in new[] { ("n", typeof(long)), ("n", typeof(double)), ("step", typeof(long)) })
                {
                    try { prog = compile.Invoke(null, new object[] { src, arg, typeof(int), res }); break; }
                    catch (TargetInvocationException e) { first ??= e; }
                }
                if (prog == null) throw first!;
                var code = (int[])codeOf.GetValue(prog)!;
                long h = 17; foreach (var c in code) h = h * 31 + c;
                r = $"{code.Length} {h:x16}";
                if (Environment.GetEnvironmentVariable("CHASH_DUMP") is string dir) System.IO.File.WriteAllText(System.IO.Path.Combine(dir, t.Name + ".txt"), string.Join(" ", code));
            }
            catch (TargetInvocationException e) { r = "error " + e.InnerException!.GetType().Name + " " + e.InnerException.Message; }
            Console.WriteLine($"{t.Name,-24} {r}");
        }
    }
}
