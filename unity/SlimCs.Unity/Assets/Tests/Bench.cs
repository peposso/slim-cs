using System;
using System.Collections.Generic;
using System.Diagnostics;
using Unity.PerformanceTesting;

namespace SlimCs.PerfTests
{
    /// <summary>
    /// Measures with the Performance Testing package when it drives the test (Test Runner / -runTests),
    /// otherwise (RuntimeUnitTestToolkit player) with a Stopwatch, logging "[PERF] name median min max" lines.
    /// </summary>
    public static class Bench
    {
        public const int Warmup = 2;
        public const int Measurements = 11;

        // player arg: -perfFilter A,B;C,D  (substring match on workload names: any of A,B and any of C,D; default: all)
        static readonly string[][] Filter = ParseFilter();

        static string[][] ParseFilter()
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            // Android: `adb shell am start ... --es perfFilter A,B` (see unity/run-android.ps1). The other engines have
            // no Android native plugins here, so the default is SlimCs and the native baselines only.
            using (var player = new UnityEngine.AndroidJavaClass("com.unity3d.player.UnityPlayer"))
            using (var activity = player.GetStatic<UnityEngine.AndroidJavaObject>("currentActivity"))
            using (var intent = activity.Call<UnityEngine.AndroidJavaObject>("getIntent"))
            {
                var f = intent.Call<string>("getStringExtra", "perfFilter");
                return Groups(string.IsNullOrEmpty(f) ? "Native,SlimCs" : f);
            }
#endif
            var args = Environment.GetCommandLineArgs();
            for (int i = 0; i < args.Length - 1; i++)
                if (args[i] == "-perfFilter") return Groups(args[i + 1]);
            return null;
        }

        static string[][] Groups(string f) => Array.ConvertAll(f.Split(';'), g => g.Split(','));

        public static bool Enabled(string name)
        {
            if (Filter == null) return true;
            foreach (var g in Filter)
            {
                bool any = false;
                foreach (var f in g) if (name.Contains(f)) { any = true; break; }
                if (!any) return false;
            }
            return true;
        }

#if ENABLE_IL2CPP && !UNITY_EDITOR
        // IL2CPP has no allocation counter (GetAllocatedBytesForCurrentThread is 0): the GC is off for the one call, so the
        // growth of the used heap is what it allocated (Boehm rounds each object up to 16 bytes)
        [System.Runtime.InteropServices.DllImport("__Internal")] static extern void il2cpp_gc_disable();
        [System.Runtime.InteropServices.DllImport("__Internal")] static extern void il2cpp_gc_enable();
        [System.Runtime.InteropServices.DllImport("__Internal")] static extern long il2cpp_gc_get_used_size();

        static string AllocOf(Action action)
        {
            il2cpp_gc_disable();
            try
            {
                long u0 = il2cpp_gc_get_used_size();
                action();
                return (il2cpp_gc_get_used_size() - u0) + "B";
            }
            finally { il2cpp_gc_enable(); }
        }
#else
        static string AllocOf(Action action)
        {
            long b0 = GC.GetAllocatedBytesForCurrentThread();
            action();
            return (GC.GetAllocatedBytesForCurrentThread() - b0) + "B";
        }
#endif

        public static void Run(string name, Action action)
        {
            if (PerformanceTest.Active != null)
            {
                Measure.Method(action)
                    .SampleGroup(new SampleGroup(name, SampleUnit.Millisecond))
                    .WarmupCount(Warmup)
                    .MeasurementCount(Measurements)
                    .Run();
                return;
            }

            for (int i = 0; i < Warmup; i++) action();
            // bytes allocated by one call after warm-up (CoreCLR: AllocTests)
            string alloc = AllocOf(action);
            var samples = new List<double>(Measurements);
            var sw = new Stopwatch();
            for (int i = 0; i < Measurements; i++)
            {
                sw.Restart();
                action();
                sw.Stop();
                samples.Add(sw.Elapsed.TotalMilliseconds);
            }
            samples.Sort();
            UnityEngine.Debug.Log($"[PERF] {name} median={samples[samples.Count / 2]:F3}ms min={samples[0]:F3}ms max={samples[samples.Count - 1]:F3}ms alloc={alloc}");
        }
    }
}
