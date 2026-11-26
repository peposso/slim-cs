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

        // player arg: -perfFilter A,B  (substring match on workload names; default: all)
        static readonly string[] Filter = ParseFilter();

        static string[] ParseFilter()
        {
            var args = Environment.GetCommandLineArgs();
            for (int i = 0; i < args.Length - 1; i++)
                if (args[i] == "-perfFilter") return args[i + 1].Split(',');
            return null;
        }

        public static bool Enabled(string name)
        {
            if (Filter == null) return true;
            foreach (var f in Filter) if (name.Contains(f)) return true;
            return false;
        }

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
            UnityEngine.Debug.Log($"[PERF] {name} median={samples[samples.Count / 2]:F3}ms min={samples[0]:F3}ms max={samples[samples.Count - 1]:F3}ms");
        }
    }
}
