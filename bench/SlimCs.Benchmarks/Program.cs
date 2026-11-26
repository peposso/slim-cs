using BenchmarkDotNet.Attributes;
using BenchmarkDotNet.Running;
using SlimCs;

BenchmarkSwitcher.FromAssembly(typeof(LoopBench).Assembly).Run(args);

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

    Func<int, int> _calli = null!;
    [GlobalSetup(Target = nameof(Calli))] public void SetupCalli() => _calli = global::SlimCs.Experimental.CalliVm.CompileInt("n", Src);
    [Benchmark] public int Calli() => _calli(N);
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

    Func<int, int> _calli = null!;
    [GlobalSetup(Target = nameof(Calli))] public void SetupCalli() => _calli = global::SlimCs.Experimental.CalliVm.CompileInt("n", Src);
    [Benchmark] public int Calli() => _calli(N);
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

    Func<int, double> _calli = null!;
    [GlobalSetup(Target = nameof(Calli))] public void SetupCalli() => _calli = global::SlimCs.Experimental.CalliVm.CompileDouble("n", Src);
    [Benchmark] public double Calli() => _calli(N);
}
