#if !SLIMCS // shared with the runtime: a script compiler uses the host's
#if SLIMCS_PROF
namespace SlimCs
{
    /// <summary>
    /// Dynamic opcode counts and times (build with -p:DefineConstants=SLIMCS_PROF). Prev/op pairs show fusion candidates.
    /// Time: the gap between two Hits is charged to the first op (a host call made by an op, and the host after Ret, count
    /// for that op; Ext ops are one row). Hit itself costs about Overhead ticks: subtract it (Calibrate).
    /// </summary>
    public static class Prof
    {
        public static readonly long[] Ops = new long[1024];
        public static readonly long[] Pairs = new long[1024 * 1024];
        public static readonly long[] Ticks = new long[1024];
        static int _prev;
        static long _last;
        public static double Overhead; // ticks per Hit with nothing in between

        public static void Hit(int op)
        {
            long t = System.Diagnostics.Stopwatch.GetTimestamp();
            Ticks[_prev] += t - _last;
            _last = t;
            if ((uint)op >= 1024u) return; // Ext sub-ops mapped above the table (900 + sub, ...) must stay below 1024
            Ops[op]++; Pairs[_prev * 1024 + op]++; _prev = op;
        }

        /// <summary>Ops that may allocate (docs/PERF_NOTES.md (GC P2-5)): their sites are counted.</summary>
        public static bool Allocates(int op) => op == Op.NewObj || op == Op.MkLambda || op == Op.EnumBegin || op == Op.CallR || op == Op.Concat || op == Op.NewArr || op == Op.RenewS || op == Op.CloneS;

        /// <summary>Per op * 1000000 + code offset: how often an allocating op there ran (where the allocations come from).</summary>
        public static readonly System.Collections.Generic.Dictionary<int, long> Sites = new System.Collections.Generic.Dictionary<int, long>();
        /// <summary>Per function entry: how often CallGo called it (functions that are not inlined).</summary>
        public static readonly System.Collections.Generic.Dictionary<int, long> Calls = new System.Collections.Generic.Dictionary<int, long>();
        public static void Call(int entry) { Calls.TryGetValue(entry, out var c); Calls[entry] = c + 1; }
        public static long RenewMiss;
        public static readonly System.Collections.Generic.Dictionary<int, (string Name, string? Why)> Funcs = new System.Collections.Generic.Dictionary<int, (string, string?)>(); // RenewS that found no box to reuse (allocated)
        public static void Site(int at) { Sites.TryGetValue(at, out var c); Sites[at] = c + 1; }

        // host calls: how often each CallD invoker / CallR site / CallW wrapper ran, and the method each one calls (set by
        // the compiler: Compiler.EmitCallTail)
        public static readonly System.Collections.Generic.Dictionary<object, long> Objs = new System.Collections.Generic.Dictionary<object, long>(ByRef.Instance);
        public static readonly System.Collections.Generic.Dictionary<long, long> Fns = new System.Collections.Generic.Dictionary<long, long>();
        public static readonly System.Collections.Generic.Dictionary<object, System.Reflection.MethodBase> ObjMethods = new System.Collections.Generic.Dictionary<object, System.Reflection.MethodBase>(ByRef.Instance);
        public static readonly System.Collections.Generic.Dictionary<long, System.Reflection.MethodBase> FnMethods = new System.Collections.Generic.Dictionary<long, System.Reflection.MethodBase>();
        sealed class ByRef : System.Collections.Generic.IEqualityComparer<object>
        {
            public static readonly ByRef Instance = new ByRef();
            public new bool Equals(object? a, object? b) => ReferenceEquals(a, b);
            public int GetHashCode(object o) => System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(o);
        }
        public static void Obj(object? o) { if (o == null) return; Objs.TryGetValue(o, out var c); Objs[o] = c + 1; }
        public static void Fn(int lo, int hi) { long p = (uint)lo | (long)hi << 32; Fns.TryGetValue(p, out var c); Fns[p] = c + 1; }

        public static void Reset()
        {
            Sites.Clear(); Calls.Clear(); RenewMiss = 0; Objs.Clear(); Fns.Clear();
            System.Array.Clear(Ops, 0, Ops.Length); System.Array.Clear(Pairs, 0, Pairs.Length); System.Array.Clear(Ticks, 0, Ticks.Length);
            _prev = 0; _last = System.Diagnostics.Stopwatch.GetTimestamp();
        }

        public static void Calibrate()
        {
            const int n = 2_000_000;
            for (int k = 0; k < 3; k++)
            {
                Reset();
                for (int i = 0; i < n; i++) Hit(1023);
                Overhead = (double)Ticks[1023] / n;
            }
            Reset();
        }
    }
}
#endif
#endif
