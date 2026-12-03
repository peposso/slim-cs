using BenchmarkDotNet.Attributes;
using BenchmarkDotNet.Running;
using SlimCs;

[assembly: SlimCsExport(typeof(System.Numerics.Vector3))]
[assembly: SlimCsExport(typeof(System.MathF))]
[assembly: SlimCsExport(typeof(System.Math))]
[assembly: SlimCsExport(typeof(SlimCs.Workloads.TreeNode))]

if (args.Length > 0 && args[0] == "quick") { if (args.Length > 1) Quick.Only = args[1]; Quick.Run(); return; }
if (args.Length > 0 && args[0] == "ctime") { for (int i = 0; i < 8; i++) { long a0 = GC.GetAllocatedBytesForCurrentThread(); var sw = System.Diagnostics.Stopwatch.StartNew(); SlimScript.Compile<int, long>("n", SlimCs.Workloads.StbBench.Script); Console.WriteLine($"Stb compile {sw.Elapsed.TotalMilliseconds:F0} ms, {(GC.GetAllocatedBytesForCurrentThread() - a0) / 1024} KB"); }
    return; }
// clong [seconds]: compiles the 25-function script of the engine comparison (unity Engines.cs LongCs) in a loop, for dotnet-trace
if (args.Length > 0 && args[0] == "clong") { CompileLong.Run(args.Length > 1 ? double.Parse(args[1]) : 3); return; }
// cshort [seconds]: the same with the single Fib function (Compile.SlimCs of the Unity comparison): the fixed cost of a compile
if (args.Length > 0 && args[0] == "cshort") { CompileLong.Run(args.Length > 1 ? double.Parse(args[1]) : 3, CompileLong.Short, 55); return; }
if (args.Length > 0 && args[0] == "cself") { CompileSelf.Run(args.Length > 1 ? int.Parse(args[1]) : 5); return; }
if (args.Length > 0 && args[0] == "chash") { CodeHash.Run(); return; }
if (args.Length > 0 && args[0] == "ctypes") { CompileAllocs.Run(args.Length > 1 ? int.Parse(args[1]) : 30); return; }
if (args.Length > 0 && args[0] == "cstacks") { CompileAllocStacks.Run(args.Length > 1 ? int.Parse(args[1]) : 30, args.Length > 2 ? int.Parse(args[2]) : 2, args.Length > 3 ? args[3] : null); return; }
if (args.Length > 1 && args[0] == "dump") { Dump.Run(System.IO.File.ReadAllText(args[1])); return; }
#if SLIMCS_PROF
if (args.Length > 0 && args[0] == "prof") { ProfRun.Run(args); return; }
#endif
BenchmarkSwitcher.FromAssembly(typeof(LoopBench).Assembly).Run(args);

/// <summary>`dotnet run -c Release -- dump file.cs`: the bytecode of a script (parameter int n, result long), one op per line.</summary>
static class Dump
{
    public static void Run(string src)
    {
        const System.Reflection.BindingFlags F = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.Instance;
        var prog = (ScriptProgram)typeof(SlimScript).GetMethod("CompileProgram", F)!.Invoke(null, new object[] { src, "n", typeof(int), typeof(long) })!;
        var code = (int[])typeof(ScriptProgram).GetProperty("Code", F)!.GetValue(prog)!;
        if (Environment.GetEnvironmentVariable("DUMP_AT") is string at)
        {
            // the source line of each code offset (PosMap: pairs of end offset, source position)
            var pm = (int[])typeof(ScriptProgram).GetField("PosMap", F | System.Reflection.BindingFlags.Public)!.GetValue(prog)!;
            foreach (var a in at.Split(','))
            {
                int off = int.Parse(a), pos = -1;
                for (int k = 0; k + 1 < pm.Length; k += 2) if (pm[k] > off) { pos = pm[k + 1]; break; }
                int ls = pos < 0 ? 0 : src.LastIndexOf('\n', Math.Max(0, pos - 1)) + 1, le = pos < 0 ? 0 : src.IndexOf('\n', pos);
                Console.WriteLine($"@{off}: line {src.Take(Math.Max(0, pos)).Count(c => c == '\n') + 1}: {(pos < 0 ? "?" : src[ls..(le < 0 ? src.Length : le)].Trim())}");
            }
            return;
        }
        var op = typeof(SlimScript).Assembly.GetType("SlimCs.Op")!;
        var names = (string[])op.GetField("Names")!.GetValue(null)!;
        var ar = (byte[])op.GetField("Arity")!.GetValue(null)!;
        var en = (string[])op.GetField("ExtNames")!.GetValue(null)!;
        var ea = (byte[])op.GetField("ExtArity")!.GetValue(null)!;
        for (int i = 0; i < code.Length;)
        {
            int o = code[i];
            if (o < 0 || o >= names.Length) { Console.WriteLine($"{i,6}: ? {o}"); i++; continue; }
            string nm = names[o]; int n = ar[o];
            if (nm == "Ext") { nm = "Ext." + en[code[i + 1]]; n = 1 + ea[code[i + 1]]; }
            else if (nm == "CallW") n = 3 + code[i + 3];
            else if (nm == "CallD" || nm == "CallR") n = 2 + code[i + 2];
            Console.WriteLine($"{i,6}: {nm,-14} {string.Join(" ", code[(i + 1)..Math.Min(code.Length, i + 1 + n)])}");
            i += 1 + n;
        }
    }
}

/// <summary>Seconds-long Stopwatch check for day-to-day work: `dotnet run -c Release -- quick`.</summary>
static class Quick
{
    public static void Run()
    {
        const int n = 1_000_000;
        var loop = new LoopBench { N = n }; loop.Setup();
        var fib = new FibBench { N = n }; fib.Setup();
        var flt = new FloatBench { N = n }; flt.Setup();
        var call = SlimScript.Compile<float, float>("x", "x * x + 1");
        Func<float, float> nativeCall = x => x * x + 1;
        Console.WriteLine($"{"workload",-8} {"native ms",10} {"SlimCs ms",10} {"ratio",7}");
        Row("Loop", () => loop.NativeCs(), () => loop.SlimCs());
        Row("Fib", () => fib.NativeCs(), () => fib.SlimCs());
        Row("Float", () => flt.NativeCs(), () => flt.SlimCs());
        Row("Call", () => Calls(nativeCall), () => Calls(call));
        var arr = new int[1000];
        var arrS = SlimScript.Compile<int[], int>("a", "int s = 0; for (int k = 0; k < 1000; k++) { for (int i = 0; i < a.Length; i++) a[i] = a[i] + i; foreach (var x in a) s += x & 7; } s");
        Row("Array", () => NativeArr(arr), () => arrS(arr));
        var list = new System.Collections.Generic.List<int>(); for (int i = 0; i < n; i++) list.Add(i);
        var lamS = SlimScript.Compile<System.Collections.Generic.List<int>, int>("l", "int s = 0; l.ForEach(x => s += x & 7); s");
        Row("Lambda", () => { int s = 0; list.ForEach(x => s += x & 7); return s; }, () => lamS(list));
        var vec = SlimScript.Compile<System.Numerics.Vector3, int, System.Numerics.Vector3>("v", "n",
            "var p = Vector3.Zero; var d = v; for (int i = 0; i < n; i++) { p = p + d * 0.5f; d.Y -= 0.01f; } p");
        Row("Vector3", () => NativeVec(System.Numerics.Vector3.One, n / 10), () => vec(System.Numerics.Vector3.One, n / 10));
        SlimBindings.UseGeneratedWrappers = false;
        var vecD = SlimScript.Compile<System.Numerics.Vector3, int, System.Numerics.Vector3>("v", "n",
            "var p = Vector3.Zero; var d = v; for (int i = 0; i < n; i++) { p = p + d * 0.5f; d.Y -= 0.01f; } p");
        SlimBindings.UseGeneratedWrappers = true;
        Row("Vec3(dlg)", () => NativeVec(System.Numerics.Vector3.One, n / 10), () => vecD(System.Numerics.Vector3.One, n / 10));
        // miniray (C ray marcher, see Workloads/MiniRay.cs): every 10th pixel of 600x220, 3 bounces, many calls / Vector3 / MathF
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var ray = SlimScript.Compile<int, long>("step", SlimCs.Workloads.MiniRay.Script);
        Console.WriteLine($"MiniRay compile {sw.Elapsed.TotalMilliseconds:F1} ms");
        if (ray(10) != SlimCs.Workloads.MiniRay.Native(10)) throw new Exception("MiniRay: checksums differ");
        Row("MiniRay", () => SlimCs.Workloads.MiniRay.Native(10), () => ray(10));
        // the same miniray as WebAssembly in WACS (pure C# wasm interpreter), each execution mode
        foreach (var mode in new[] { SlimCs.Workloads.MiniRayWasm.Mode.Plain, SlimCs.Workloads.MiniRayWasm.Mode.Super, SlimCs.Workloads.MiniRayWasm.Mode.Switch, SlimCs.Workloads.MiniRayWasm.Mode.SwitchSuper })
        {
            sw.Restart();
            var w = SlimCs.Workloads.MiniRayWasm.Load(mode);
            double load = sw.Elapsed.TotalMilliseconds;
            long got = w(10);
            Console.Write($"(WACS {mode}: load {load:F1} ms, checksum {got}{(got == SlimCs.Workloads.MiniRay.Native(10) ? "" : " DIFFERS")}) ");
            Row("Ray WACS", () => SlimCs.Workloads.MiniRay.Native(10), () => w(10));
        }
        {
            sw.Restart();
            var aot = new MiniRayAot.MiniRayLinked.Module(); // WACS transpiler: wasm -> .NET assembly (JIT-compiled here)
            Console.Write($"(WACS AOT: load {sw.Elapsed.TotalMilliseconds:F1} ms, checksum {aot.run(10)}) ");
            Row("Ray WACSAot", () => SlimCs.Workloads.MiniRay.Native(10), () => aot.run(10));
        }
        Work("Fannkuch", SlimCs.Workloads.Fannkuch.Script, n => SlimCs.Workloads.Fannkuch.Native(n), 9);
        Work("NBody", SlimCs.Workloads.NBody.Script, n => SlimCs.Workloads.NBody.Native(n), 200000);
        Work("BinTrees", SlimCs.Workloads.BinaryTrees.Script, n => SlimCs.Workloads.BinaryTrees.Native(n), 12);
        Work("Virtual", SlimCs.Workloads.VirtualCalls.Script, n => SlimCs.Workloads.VirtualCalls.Native(n), 200);
        Work("BinTreesHost", SlimCs.Workloads.BinaryTrees.ScriptHost, n => SlimCs.Workloads.BinaryTrees.Native(n), 12);
        Work("AStar", SlimCs.Workloads.AStar.Script, n => SlimCs.Workloads.AStar.Native(n), 40);
        // everyday algorithms (Algorithms.cs)
        Work("QSort", SlimCs.Workloads.QuickSort.Script, n => SlimCs.Workloads.QuickSort.Native(n), 200000);
        Work("Crc32", SlimCs.Workloads.Crc32.Script, n => SlimCs.Workloads.Crc32.Native(n), 1000000);
        Work("Fnv", SlimCs.Workloads.Fnv.Script, n => SlimCs.Workloads.Fnv.Native(n), 100000);
        Work("Sieve", SlimCs.Workloads.Sieve.Script, n => SlimCs.Workloads.Sieve.Native(n), 2000000);
        Work("Dict", SlimCs.Workloads.DictCount.Script, n => SlimCs.Workloads.DictCount.Native(n), 200000);
        foreach (var (name, src, native) in SlimCs.Workloads.LinqOps.All) Work("L." + name, src, native, 2000);
        // an unmodified OSS source as a script: MiniJSON parse + serialize (MiniJsonBench.g.cs)
        Work("MiniJson", SlimCs.Workloads.MiniJsonBench.Script, n => SlimCs.Workloads.MiniJsonBench.Native(n), 2000);
        // QoiSharp encode + decode of a 256x256 RGBA image (QoiBench.g.cs)
        Work("Qoi", SlimCs.Workloads.QoiBench.Script, n => SlimCs.Workloads.QoiBench.Native(n), 256);
        // BigGustave: build then decode a 128x128 RGBA PNG (PngBench.g.cs)
        Work("Png", SlimCs.Workloads.PngBench.Script, n => SlimCs.Workloads.PngBench.Native(n), 128);
        // SafeStbImageSharp: a 128x128 JPEG and PNG decoded (StbBench.g.cs)
        Work("Stb", SlimCs.Workloads.StbBench.Script, n => SlimCs.Workloads.StbBench.Native(n), 1);
    }

    // a Workloads.cs program: compile, check the script's result equals the native one, then time both
    public static string? Only; // `quick Png`: only the Workloads.cs programs of that name

    static void Work<T>(string name, string script, Func<int, T> native, int n)
    {
        if (Only != null && name != Only && !name.StartsWith(Only + ".")) return;
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var f = SlimScript.Compile<int, T>("n", script);
        double ms = sw.Elapsed.TotalMilliseconds;
        T a = native(n), b = f(n);
        if (!Equals(a, b)) throw new Exception($"{name}: native {a} != script {b}");
        Console.Write($"({name}: compile {ms:F1} ms, result {a}) ");
        Row(name, () => native(n)!, () => f(n)!);
    }

    static System.Numerics.Vector3 NativeVec(System.Numerics.Vector3 v, int n)
    {
        var p = System.Numerics.Vector3.Zero; var d = v;
        for (int i = 0; i < n; i++) { p = p + d * 0.5f; d.Y -= 0.01f; }
        return p;
    }

    static int NativeArr(int[] a)
    {
        int s = 0;
        for (int k = 0; k < 1000; k++) { for (int i = 0; i < a.Length; i++) a[i] = a[i] + i; foreach (var x in a) s += x & 7; }
        return s;
    }

    static float Calls(Func<float, float> f) { float s = 0; for (int i = 0; i < 1_000_000; i++) s += f(i); return s; }

    static void Row(string name, Func<object> native, Func<object> slim)
    {
        double a = Median(native), b = Median(slim);
        Console.WriteLine($"{name,-8} {a,10:F3} {b,10:F3} {b / a,6:F1}x");
    }

    static double Median(Func<object> f)
    {
        for (int i = 0; i < 3; i++) f();
        var t = new double[11];
        var sw = new System.Diagnostics.Stopwatch();
        for (int i = 0; i < t.Length; i++) { sw.Restart(); f(); t[i] = sw.Elapsed.TotalMilliseconds; }
        Array.Sort(t);
        return t[t.Length / 2];
    }
}

[MemoryDiagnoser]
public class LoopBench
{
    [Params(1_000_000)]
    public int N;

    Func<int, int> _slim = null!;

    [GlobalSetup]
    public void Setup() =>
        _slim = SlimScript.Compile<int, int>("n", Src);
    const string Src = "int sum = 0; for (int i = 0; i < n; i++) sum += i & 7; sum";

    [Benchmark(Baseline = true)]
    public int NativeCs()
    {
        int sum = 0;
        for (int i = 0; i < N; i++) sum += i & 7;
        return sum;
    }

    [Benchmark] public int SlimCs() => _slim(N);

}

[MemoryDiagnoser]
public class FibBench
{
    [Params(1_000_000)]
    public int N;

    Func<int, int> _slim = null!;

    [GlobalSetup]
    public void Setup() =>
        _slim = SlimScript.Compile<int, int>("n", Src);
    const string Src = "int a = 0, b = 1; for (int i = 0; i < n; i++) { int t = a + b; a = b; b = t; } a";

    [Benchmark(Baseline = true)]
    public int NativeCs()
    {
        int a = 0, b = 1;
        for (int i = 0; i < N; i++) { int t = a + b; a = b; b = t; }
        return a;
    }

    [Benchmark] public int SlimCs() => _slim(N);

}

[MemoryDiagnoser]
public class FloatBench
{
    [Params(1_000_000)]
    public int N;

    Func<int, double> _slim = null!;

    [GlobalSetup]
    public void Setup() =>
        _slim = SlimScript.Compile<int, double>("n", Src);
    const string Src = "double s = 0; for (int i = 1; i <= n; i++) { double x = i; s += 1.0 / (x * x); } s";

    [Benchmark(Baseline = true)]
    public double NativeCs()
    {
        double s = 0;
        for (int i = 1; i <= N; i++) { double x = i; s += 1.0 / (x * x); }
        return s;
    }

    [Benchmark] public double SlimCs() => _slim(N);

}

#if SLIMCS_PROF
/// <summary>
/// `dotnet run -c Release -p:DefineConstants=SLIMCS_PROF -- prof [--save|--cmp] [file]`: dynamic opcode mix per workload.
/// --save writes each workload's op total to the baseline file (default bench/ops_baseline.txt); --cmp prints the change
/// against it (op counts do not move with IL2CPP code placement noise, unlike times).
/// </summary>
static class ProfRun
{
    public static void Run(string[] args)
    {
        string mode = args.Length > 1 ? args[1] : "";
        string file = args.Length > 2 ? args[2] : Path.Combine(FindRoot(), "bench", "ops_baseline.txt");
        var totals = new List<(string Name, long Ops)>();
        var names = new string[1024];
        foreach (var f in typeof(SlimScript).Assembly.GetType("SlimCs.Op")!.GetFields())
            if (f.IsLiteral && f.FieldType == typeof(int) && (int)f.GetValue(null)! is >= 0 and < 1024) names[(int)f.GetValue(null)!] = f.Name;
        Prof.Calibrate();
        Console.WriteLine($"Hit overhead {Prof.Overhead * 1e9 / System.Diagnostics.Stopwatch.Frequency:F1} ns");
        void One(string name, Action run)
        {
            run(); Prof.Reset();
            long b0 = GC.GetAllocatedBytesForCurrentThread();
            run();
            long alloc = GC.GetAllocatedBytesForCurrentThread() - b0;
            long tot = 0; foreach (var c in Prof.Ops) tot += c;
            Console.WriteLine($"== {name}: {tot:N0} ops, {alloc / 1024.0:N0} KB allocated (profiling on)");
            totals.Add((name, tot));
            var idx = Enumerable.Range(0, 1024).Where(i => Prof.Ops[i] > 0).OrderByDescending(i => Prof.Ops[i]).Take(14).Concat(Enumerable.Range(0, 1024).Where(i => Prof.Ops[i] > 0 && (names[i] is "CloneS" or "NewObj" or "FillS" or "RenewS" or "NewArr" or "MkLambda" or "Box" or "Concat" or "CallR" || names[i] != null && names[i].StartsWith("New")))).Distinct();
            foreach (var i in idx) Console.WriteLine($"  {names[i],-14} {Prof.Ops[i] * 100.0 / tot,5:F1}%  x{Prof.Ops[i]:N0}");
            // time per op (Hit overhead subtracted): where the time goes, and the slow ops
            double tick = 1e9 / System.Diagnostics.Stopwatch.Frequency;
            double net(int i) => Math.Max(0, Prof.Ticks[i] - Prof.Overhead * Prof.Ops[i]);
            double totT = 0; for (int i = 0; i < 1024; i++) totT += net(i);
            Console.WriteLine($"  time (net {totT * tick / 1e6:F1} ms, {totT * tick / tot:F2} ns/op):");
            foreach (var i in Enumerable.Range(0, 1024).Where(i => Prof.Ops[i] > 0).OrderByDescending(net).Take(10))
                Console.WriteLine($"    {names[i],-14} {net(i) * 100 / totT,5:F1}%  {net(i) * tick / Prof.Ops[i],7:F2} ns/op  x{Prof.Ops[i]:N0}");
            var pr = Enumerable.Range(0, 1024 * 1024).Where(i => Prof.Pairs[i] > 0).OrderByDescending(i => Prof.Pairs[i]).Take(8);
            Console.Write("  pairs:");
            foreach (var i in pr) Console.Write($" {names[i / 1024]}>{names[i % 1024]} {Prof.Pairs[i] * 100.0 / tot:F1}%;");
            Console.WriteLine();
            if (Environment.GetEnvironmentVariable("PROF_SITES") == name)
                foreach (var kv in Prof.Sites.OrderByDescending(k => k.Value).Take(40)) Console.WriteLine($"  {names[kv.Key / 1000000]} @{kv.Key % 1000000} x{kv.Value:N0}");
            if (Environment.GetEnvironmentVariable("PROF_CALLS") == name)
                foreach (var kv in Prof.Calls.OrderByDescending(k => k.Value).Take(15))
                    Console.WriteLine(Prof.Funcs.TryGetValue(kv.Key, out var fn) ? $"  call {fn.Name,-40} x{kv.Value,9:N0}  {fn.Why ?? "(inlinable: depth / args)"}" : $"  call @{kv.Key} x{kv.Value:N0}");
        }
        var ray = SlimScript.Compile<int, long>("step", SlimCs.Workloads.MiniRay.Script);
        One("MiniRay", () => ray(10));
        var fk = SlimScript.Compile<int, long>("n", SlimCs.Workloads.Fannkuch.Script); One("Fannkuch", () => fk(9));
        var nb = SlimScript.Compile<int, double>("n", SlimCs.Workloads.NBody.Script); One("NBody", () => nb(20000));
        var bt = SlimScript.Compile<int, long>("n", SlimCs.Workloads.BinaryTrees.Script); One("BinTrees", () => bt(12));
        var bth = SlimScript.Compile<int, long>("n", SlimCs.Workloads.BinaryTrees.ScriptHost); One("BinTreesHost", () => bth(12));
        var asr = SlimScript.Compile<int, long>("n", SlimCs.Workloads.AStar.Script); One("AStar", () => asr(40));
        foreach (var (name, src, n) in new[] { ("QSort", SlimCs.Workloads.QuickSort.Script, 200000), ("Crc32", SlimCs.Workloads.Crc32.Script, 1000000),
                     ("Fnv", SlimCs.Workloads.Fnv.Script, 100000), ("Sieve", SlimCs.Workloads.Sieve.Script, 2000000), ("Dict", SlimCs.Workloads.DictCount.Script, 200000), ("MiniJson", SlimCs.Workloads.MiniJsonBench.Script, 2000), ("Qoi", SlimCs.Workloads.QoiBench.Script, 256), ("Png", SlimCs.Workloads.PngBench.Script, 128), ("Stb", SlimCs.Workloads.StbBench.Script, 1) })
        {
            var f = SlimScript.Compile<int, long>("n", src); One(name, () => f(n));
            if (name == "Stb")
            {
                SlimCs.Workloads.StbBench.Native(n);
                long a0 = GC.GetAllocatedBytesForCurrentThread(); SlimCs.Workloads.StbBench.Native(n);
                Console.WriteLine($"  (native Stb: {(GC.GetAllocatedBytesForCurrentThread() - a0) / 1024.0:N0} KB allocated)");
                Console.WriteLine($"  (RenewS misses: {Prof.RenewMiss:N0})");
            }
        }
        if (mode == "--save")
        {
            File.WriteAllLines(file, totals.Select(t => $"{t.Name} {t.Ops}"));
            Console.WriteLine($"saved {file}");
        }
        else if (mode == "--cmp")
        {
            var bas = File.ReadAllLines(file).Select(l => l.Split(' ')).ToDictionary(a => a[0], a => long.Parse(a[1]));
            Console.WriteLine($"== ops vs {file}");
            foreach (var (name, ops) in totals)
                Console.WriteLine(bas.TryGetValue(name, out var b)
                    ? $"  {name,-14} {b,15:N0} -> {ops,15:N0}  {(ops - b) * 100.0 / b,+7:+0.0;-0.0;0.0}%"
                    : $"  {name,-14} {"(new)",15} -> {ops,15:N0}");
        }
    }

    static string FindRoot()
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d != null; d = d.Parent)
            if (File.Exists(Path.Combine(d.FullName, "AGENTS.md"))) return d.FullName;
        return Directory.GetCurrentDirectory();
    }
}
#endif

static class CompileLong
{
    public static readonly string Src = string.Concat(System.Linq.Enumerable.Range(0, 25).Select(k =>
        $"int F{k}(int n) {{ int a = 0, b = 1; for (int i = 0; i < n; i++) {{ int t = a + b; a = b; b = t; }} return a{(k > 0 ? " + F" + (k - 1) + "(n)" : "")}; }}\n")) + "F24(n)";

    public const string Short = "int a = 0, b = 1; for (int i = 0; i < n; i++) { int t = a + b; a = b; b = t; } a";

    public static void Run(double seconds, string? src = null, int expect = 25 * 55)
    {
        var Src = src ?? CompileLong.Src;
        if (SlimScript.Compile<int, int>("n", Src)(10) != expect) throw new Exception("wrong result");
        for (int round = 0; round < 3; round++)
        {
            var sw = System.Diagnostics.Stopwatch.StartNew(); int k = 0;
            long a0 = GC.GetAllocatedBytesForCurrentThread();
            while (sw.Elapsed.TotalSeconds < seconds) { SlimScript.Compile<int, int>("n", Src); k++; }
            Console.WriteLine($"clong: {sw.Elapsed.TotalMilliseconds / k:F3} ms per compile ({k} compiles), {(GC.GetAllocatedBytesForCurrentThread() - a0) / k / 1024} KB each");
        }
    }
}
