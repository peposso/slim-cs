using System;

namespace SlimCs
{
    /// <summary>`x[a..b]` in scripts (the parser calls Slice; a missing end is int.MaxValue). Non-generic overloads for
    /// the common element types: IL2CPP has no AOT code for a generic one over a value type.</summary>
    public static class ScriptRanges
    {
        /// <summary>m.Span[i] (Compiler.BindIndex).</summary>
        public static T At<T>(Memory<T> m, int i) => m.Span[i];
        public static T At<T>(ReadOnlyMemory<T> m, int i) => m.Span[i];
        public static byte At(Memory<byte> m, int i) => m.Span[i]; // (no AOT code for the generic one over a value type)
        public static float At(Memory<float> m, int i) => m.Span[i];
        public static int At(Memory<int> m, int i) => m.Span[i];
        public static char At(ReadOnlyMemory<char> m, int i) => m.Span[i];
        /// <summary>A ReadOnlySpan&lt;char&gt; of a script (a ReadOnlyMemory&lt;char&gt;) over a string / a char array (the same memory, not a copy).</summary>
        public static ReadOnlyMemory<char> Mem(string s) => s.AsMemory();
        public static ReadOnlyMemory<char> Mem(string s, int start, int length) => length < 0 ? s.AsMemory(start) : s.AsMemory(start, length);
        public static ReadOnlyMemory<char> Mem(char[] a) => a;
        public static ReadOnlyMemory<char> Mem(char[] a, int start, int length) => length < 0 ? new ReadOnlyMemory<char>(a, start, a.Length - start) : new ReadOnlyMemory<char>(a, start, length);
        static int Len(int start, int end, int n)
        {
            if (end == int.MaxValue) end = n;
            if ((uint)start > (uint)end || (uint)end > (uint)n) throw new ArgumentOutOfRangeException(nameof(end));
            return end - start;
        }
        /// <summary>e.HasFlag(f) of a script enum (an int).</summary>
        public static bool HasFlag(int e, int f) => (e & f) == f;
        public static string Slice(string s, int start, int end) => s.Substring(start, Len(start, end, s.Length));
        public static byte[] Slice(byte[] a, int start, int end) { var r = new byte[Len(start, end, a.Length)]; Buffer.BlockCopy(a, start, r, 0, r.Length); return r; }
        public static char[] Slice(char[] a, int start, int end) { var r = new char[Len(start, end, a.Length)]; Array.Copy(a, start, r, 0, r.Length); return r; }
        public static int[] Slice(int[] a, int start, int end) { var r = new int[Len(start, end, a.Length)]; Array.Copy(a, start, r, 0, r.Length); return r; }
        public static float[] Slice(float[] a, int start, int end) { var r = new float[Len(start, end, a.Length)]; Array.Copy(a, start, r, 0, r.Length); return r; }
        public static double[] Slice(double[] a, int start, int end) { var r = new double[Len(start, end, a.Length)]; Array.Copy(a, start, r, 0, r.Length); return r; }
        public static long[] Slice(long[] a, int start, int end) { var r = new long[Len(start, end, a.Length)]; Array.Copy(a, start, r, 0, r.Length); return r; }
        public static T[] Slice<T>(T[] a, int start, int end) where T : class { var r = new T[Len(start, end, a.Length)]; Array.Copy(a, start, r, 0, r.Length); return r; }
    }
}
