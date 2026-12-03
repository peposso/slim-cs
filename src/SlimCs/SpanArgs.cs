#if !SLIMCS // IL2CPP only: not read by SlimCs itself (native code paths)
using System;
using System.Runtime.CompilerServices;
using System.Reflection;
using System.Runtime.InteropServices;

namespace SlimCs
{
    /// <summary>
    /// IL2CPP method-pointer calls of host methods taking Span&lt;T&gt; / ReadOnlySpan&lt;T&gt; (Compiler.SpanCall): a real span is made over the
    /// script's array / offset / length or ReadOnlyMemory&lt;char&gt;, and its 16 bytes are passed (Abi.B16). The reference inside is not
    /// tracked while it is bytes: only for IL2CPP, whose GC does not move objects (the script's slot keeps the array alive during the
    /// call). Passing works is checked once by calling Probe through the same path (Usable).
    /// </summary>
    public static unsafe class SpanArgs
    {
        /// <summary>A span's size: 16 (a reference and a length) or 24 (the portable "slow" span: _pinnable, _byteOffset, _length; Unity's corlib).</summary>
        internal static readonly int Size = typeof(Span<byte>).GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic).Length >= 3 ? 24 : 16;

        // a span's own bytes (24 read; a 16-byte span leaves 8 unused): Copy(ref Bits192) called as if it took a ref Span<T>
        // (both are one managed reference; C# 9 has no &span)
        static Bits192 Copy(ref Bits192 b) => b;
        static Bits192 Bytes<T>(Span<T> s) => ((delegate*<ref Span<T>, Bits192>)(void*)(delegate*<ref Bits192, Bits192>)&Copy)(ref s);
        static Bits192 Bytes<T>(ReadOnlySpan<T> s) => ((delegate*<ref ReadOnlySpan<T>, Bits192>)(void*)(delegate*<ref Bits192, Bits192>)&Copy)(ref s);

        static int Len(int start, int length, int n) => length < 0 ? n - start : length;

        public static Bits192 Of(ReadOnlyMemory<char> m) => Bytes(m.Span);
        public static Bits192 Of(ReadOnlyMemory<char> m, int start, int length) => Bytes(m.Span.Slice(start, Len(start, length, m.Length)));
        public static Bits192 Of(string s, int start, int length) => Bytes(s.AsSpan(start, Len(start, length, s.Length)));
        public static Bits192 Of(byte[] a, int start, int length) => Bytes(new Span<byte>(a, start, Len(start, length, a.Length)));
        public static Bits192 Of(char[] a, int start, int length) => Bytes(new Span<char>(a, start, Len(start, length, a.Length)));
        public static Bits192 Of(int[] a, int start, int length) => Bytes(new Span<int>(a, start, Len(start, length, a.Length)));
        public static Bits192 Of(long[] a, int start, int length) => Bytes(new Span<long>(a, start, Len(start, length, a.Length)));
        public static Bits192 Of(float[] a, int start, int length) => Bytes(new Span<float>(a, start, Len(start, length, a.Length)));
        public static Bits192 Of(double[] a, int start, int length) => Bytes(new Span<double>(a, start, Len(start, length, a.Length)));
        public static Bits192 Of(short[] a, int start, int length) => Bytes(new Span<short>(a, start, Len(start, length, a.Length)));
        public static Bits192 Of(ushort[] a, int start, int length) => Bytes(new Span<ushort>(a, start, Len(start, length, a.Length)));
        public static Bits192 Of(uint[] a, int start, int length) => Bytes(new Span<uint>(a, start, Len(start, length, a.Length)));
        public static Bits192 Of(ulong[] a, int start, int length) => Bytes(new Span<ulong>(a, start, Len(start, length, a.Length)));
        public static Bits192 Of(sbyte[] a, int start, int length) => Bytes(new Span<sbyte>(a, start, Len(start, length, a.Length)));
        public static Bits192 Of(bool[] a, int start, int length) => Bytes(new Span<bool>(a, start, Len(start, length, a.Length)));
        /// <summary>Elements of a reference type (one shared body on IL2CPP).</summary>
        public static Bits192 OfRefs<T>(T[] a, int start, int length) where T : class => Bytes(new Span<T>(a, start, Len(start, length, a.Length)));

        /// <summary>The probe Usable calls through a method pointer with Of(new byte[] { 7, 9 }, 0, 2).</summary>
        [MethodImpl(MethodImplOptions.NoInlining)] public static int Probe(ReadOnlySpan<byte> s) => s.Length * 100 + s[1];

        /// <summary>Why Usable is false (diagnostics).</summary>
        public static string? Why;
        static int _usable; // 0 unknown, 1 yes, -1 no
        /// <summary>Spans can go to method pointers as their bytes (Size): IL2CPP method pointers, 64-bit, and the probe reads them right.</summary>
        public static bool Usable
        {
            get
            {
                if (!SlimBindings.UseIl2CppMethodPointers || sizeof(void*) != 8) return false; // (not cached: the switch can change)
                if (_usable != 0) return _usable > 0;
                bool ok = false;
                try
                {
                    Why = !SlimBindings.UseIl2CppMethodPointers ? "no method pointers" : sizeof(void*) != 8 ? "32-bit" : "no invoker for Probe";
                    if (SlimBindings.UseIl2CppMethodPointers && sizeof(void*) == 8 && PtrInvokers.Get(typeof(SpanArgs).GetMethod(nameof(Probe))!) is Invoker inv)
                    {
                        // frame: result int at 0, the span's bytes at 16
                        byte* f = stackalloc byte[64];
                        new Span<byte>(f, 64).Clear();
                        var arr = new byte[] { 7, 9 };
                        *(Bits192*)(f + 16) = Of(arr, 0, 2);
                        int* o = stackalloc int[2]; o[0] = 0; o[1] = 16;
                        inv.Invoke(f, new object?[1], o);
                        GC.KeepAlive(arr);
                        ok = *(int*)f == 209;
                        Why = ok ? null : "probe returned " + *(int*)f;
                    }
                }
                catch (Exception e) { ok = false; Why = e.GetType().Name + ": " + e.Message; }
                _usable = ok ? 1 : -1;
                return ok;
            }
        }
    }

    /// <summary>Never runs (PtrInvokers): the method-pointer invokers of common span signatures (and Probe) compiled into IL2CPP players.</summary>
    internal static class SpanArgsKeep
    {
        static void Use<B>()
        {
            AotHint.PSF1<B, int>(); AotHint.PSF1<B, long>(); AotHint.PSF1<B, byte>(); AotHint.PSF1<B, float>(); AotHint.PSF1<B, double>(); AotHint.PSF1<B, ushort>();
            AotHint.PSF2<B, long, byte>(); AotHint.PSF2<B, long, int>(); AotHint.PSF2<B, B, byte>(); AotHint.PSF2<B, B, int>();
            AotHint.PSA2<B, B>(); AotHint.PSA2<B, long>();
            AotHint.PSF3<B, long, long, int>(); AotHint.PSF3<B, long, long, long>(); AotHint.PSF3<B, long, long, double>(); AotHint.PSF3<B, long, long, float>(); // Parse(span, style, provider)
        }
        public static void All()
        {
            Use<Abi.B16>(); Use<Abi.B24>();
            AotHint.PSF3<long, long, long, Bits192>(); AotHint.PSF1<Abi.B16, Bits192>(); AotHint.PSF3<Abi.B16, long, long, Bits192>(); // SpanArgs.Of (array / string, start, length), Of(ReadOnlyMemory<char>)
        }
    }
}
#endif
