using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using UnityEngine;

/// <summary>
/// Loop / Fib / Float / Call in C# (AOT) and in HybridCLR's interpreter (HotPerf.dll from StreamingAssets).
/// Median of 7 runs after 2 warm-ups; writes results.txt next to the player and quits.
/// </summary>
public static class Bench
{
    const int N = 1_000_000;
    static int _sinkI; static float _sinkF;

    static int Loop(int n) { int s = 0; for (int i = 0; i < n; i++) s += i & 7; return s; }
    static int Fib(int n) { int a = 0, b = 1; for (int i = 0; i < n; i++) { int t = a + b; a = b; b = t; } return a; }
    static float G(float x) => x * x + 1;
    static double Float(int n) { double s = 0; for (int i = 1; i <= n; i++) { double x = i; s += 1.0 / (x * x); } return s; }
    static double _sinkD;

    static double Median(Action a)
    {
        a(); a();
        var t = new double[7];
        for (int i = 0; i < t.Length; i++) { var sw = Stopwatch.StartNew(); a(); t[i] = sw.Elapsed.TotalMilliseconds; }
        Array.Sort(t);
        return t[t.Length / 2];
    }

    static Action Call(Func<float, float> g) => () => { float s = 0; for (int i = 0; i < N; i++) s += g(i); _sinkF = s; };

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    static void Run()
    {
        if (Application.isEditor) return;
        var outPath = Path.Combine(Path.GetDirectoryName(Application.dataPath), "results.txt");
        try
        {
            var asm = Assembly.Load(File.ReadAllBytes(Path.Combine(Application.streamingAssetsPath, "HotPerf.dll.bytes")));
            var w = asm.GetType("HotPerf.Workloads");
            var hLoop = (Func<int, int>)Delegate.CreateDelegate(typeof(Func<int, int>), w.GetMethod("Loop"));
            var hFib = (Func<int, int>)Delegate.CreateDelegate(typeof(Func<int, int>), w.GetMethod("Fib"));
            var hFloat = (Func<int, double>)Delegate.CreateDelegate(typeof(Func<int, double>), w.GetMethod("Float"));
            var hG = (Func<float, float>)Delegate.CreateDelegate(typeof(Func<float, float>), w.GetMethod("G"));
            if (hLoop(N) != Loop(N) || hFib(N) != Fib(N) || hG(3) != 10 || hFloat(N) != Float(N)) throw new Exception("HybridCLR results differ");
            var lines = new[]
            {
                $"Loop.Native {Median(() => _sinkI = Loop(N)):F3}",
                $"Loop.HybridCLR {Median(() => _sinkI = hLoop(N)):F3}",
                $"Fib.Native {Median(() => _sinkI = Fib(N)):F3}",
                $"Fib.HybridCLR {Median(() => _sinkI = hFib(N)):F3}",
                $"Float.Native {Median(() => _sinkD = Float(N)):F3}",
                $"Float.HybridCLR {Median(() => _sinkD = hFloat(N)):F3}",
                $"Call.Native {Median(Call(G)):F3}",
                $"Call.HybridCLR {Median(Call(hG)):F3}",
            };
            File.WriteAllLines(outPath, lines);
        }
        catch (Exception e) { File.WriteAllText(outPath, "ERROR " + e); }
        Application.Quit();
    }
}
