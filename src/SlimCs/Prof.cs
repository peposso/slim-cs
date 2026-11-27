#if SLIMCS_PROF
namespace SlimCs
{
    /// <summary>Dynamic opcode counts (build with -p:DefineConstants=SLIMCS_PROF). Prev/op pairs show fusion candidates.</summary>
    public static class Prof
    {
        public static readonly long[] Ops = new long[1024];
        public static readonly long[] Pairs = new long[1024 * 1024];
        static int _prev;
        public static void Hit(int op) { Ops[op]++; Pairs[_prev * 1024 + op]++; _prev = op; }
        public static void Reset() { System.Array.Clear(Ops, 0, Ops.Length); System.Array.Clear(Pairs, 0, Pairs.Length); _prev = 0; }
    }
}
#endif
