#if !SLIMCS // the runtime: not read by SlimCs itself (a script compiler uses the host's)
using System;

namespace SlimCs.Spans
{
    /// <summary>
    /// MemoryExtensions' methods of ReadOnlySpan&lt;char&gt; for scripts, where a ReadOnlySpan&lt;char&gt; is a ReadOnlyMemory&lt;char&gt;
    /// (Compiler.FindExtensions always sees this namespace).
    /// </summary>
    public static class CharSpans
    {
        public static int IndexOf(this ReadOnlyMemory<char> s, char c) => s.Span.IndexOf(c);
        public static int IndexOf(this ReadOnlyMemory<char> s, ReadOnlyMemory<char> v) => s.Span.IndexOf(v.Span);
        public static int IndexOf(this ReadOnlyMemory<char> s, string v) => s.Span.IndexOf(v.AsSpan());
        public static int LastIndexOf(this ReadOnlyMemory<char> s, char c) => s.Span.LastIndexOf(c);
        public static int IndexOfAny(this ReadOnlyMemory<char> s, char a, char b) => s.Span.IndexOfAny(a, b);
        public static bool Contains(this ReadOnlyMemory<char> s, char c) => s.Span.IndexOf(c) >= 0;
        public static bool SequenceEqual(this ReadOnlyMemory<char> s, ReadOnlyMemory<char> v) => s.Span.SequenceEqual(v.Span);
        public static bool SequenceEqual(this ReadOnlyMemory<char> s, string v) => s.Span.SequenceEqual(v.AsSpan());
        public static bool StartsWith(this ReadOnlyMemory<char> s, ReadOnlyMemory<char> v) => s.Span.StartsWith(v.Span);
        public static bool StartsWith(this ReadOnlyMemory<char> s, string v) => s.Span.StartsWith(v.AsSpan());
        public static bool EndsWith(this ReadOnlyMemory<char> s, ReadOnlyMemory<char> v) => s.Span.EndsWith(v.Span);
        public static bool EndsWith(this ReadOnlyMemory<char> s, string v) => s.Span.EndsWith(v.AsSpan());
        public static bool Equals(this ReadOnlyMemory<char> s, string v, StringComparison c) => s.Span.Equals(v.AsSpan(), c);
        public static ReadOnlyMemory<char> Trim(this ReadOnlyMemory<char> s) => s.Trim();
        public static int CompareTo(this ReadOnlyMemory<char> s, ReadOnlyMemory<char> v, StringComparison c) => s.Span.CompareTo(v.Span, c);
    }
}
#endif
