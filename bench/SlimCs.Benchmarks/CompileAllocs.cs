using System;
using System.Collections.Generic;
using System.Diagnostics.Tracing;
using System.Linq;
using SlimCs;

/// <summary>
/// `ctypes`: what the compile of the Stb script allocates, by type (the runtime's GC AllocationTick samples, one per ~100 KB).
/// </summary>
static class CompileAllocs
{
    sealed class Ticks : EventListener
    {
        public readonly Dictionary<string, long> Bytes = new Dictionary<string, long>();
        public bool On;

        protected override void OnEventSourceCreated(EventSource s)
        {
            if (s.Name == "Microsoft-Windows-DotNETRuntime") EnableEvents(s, EventLevel.Verbose, (EventKeywords)0x1); // GC
        }

        protected override void OnEventWritten(EventWrittenEventArgs e)
        {
            if (!On || e.EventName == null || !e.EventName.StartsWith("GCAllocationTick", StringComparison.Ordinal) || e.Payload == null) return;
            int ti = e.PayloadNames!.IndexOf("TypeName"), ai = e.PayloadNames.IndexOf("AllocationAmount64");
            if (ti < 0 || ai < 0) return;
            string t = (string)e.Payload[ti]!;
            long a = Convert.ToInt64(e.Payload[ai]);
            lock (Bytes) Bytes[t] = (Bytes.TryGetValue(t, out var v) ? v : 0) + a;
        }
    }

    public static void Run(int top)
    {
        using var l = new Ticks();
        SlimScript.Compile<int, long>("n", SlimCs.Workloads.StbBench.Script); // warm up
        l.On = true;
        const int N = 10;
        for (int i = 0; i < N; i++) SlimScript.Compile<int, long>("n", SlimCs.Workloads.StbBench.Script);
        l.On = false;
        System.Threading.Thread.Sleep(500); // the listener gets events on another thread
        long all;
        List<KeyValuePair<string, long>> rows;
        lock (l.Bytes) { all = l.Bytes.Values.Sum(); rows = l.Bytes.OrderByDescending(kv => kv.Value).Take(top).ToList(); }
        Console.WriteLine($"sampled {all / N / 1024} KB a compile");
        foreach (var kv in rows)
        {
            Console.WriteLine($"{kv.Value / N / 1024,8} KB  {100.0 * kv.Value / all,5:F1}%  {kv.Key}");
            if (!kv.Key.StartsWith("<>c__DisplayClass", StringComparison.Ordinal)) continue;
            // a closure: which method it belongs to and what it captures
            foreach (var t in typeof(SlimScript).Assembly.GetTypes().Where(t => t.Name == kv.Key))
                Console.WriteLine($"            in {t.DeclaringType?.Name}: captures {string.Join(", ", t.GetFields().Select(f => f.Name))}");
        }
    }
}
