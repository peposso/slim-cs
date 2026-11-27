using System;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Wacs.Transpiler.AOT
{
    /// <summary>
    /// Stand-ins for the .NET 7+ APIs a transpiled module calls. They are not in netstandard2.1 (Unity),
    /// so tools/wasm/WacsNetStandard rewrites the calls to these.
    /// </summary>
    public static class NetStandardCompat
    {
        /// <summary>RuntimeHelpers.CreateSpan: the bytes of an RVA field (a data segment), via InitializeArray into a cached array.</summary>
        public static ReadOnlySpan<T> CreateSpan<T>(RuntimeFieldHandle field) where T : unmanaged
        {
            lock (Cache)
            {
                if (Cache.TryGetValue(field, out var cached)) return (T[])cached;
                var fi = FieldInfo.GetFieldFromHandle(field);
                int bytes = Marshal.SizeOf(fi.FieldType);
                var arr = new T[bytes / Unsafe.SizeOf<T>()];
                RuntimeHelpers.InitializeArray(arr, field);
                Cache[field] = arr;
                return arr;
            }
        }

        static readonly System.Collections.Generic.Dictionary<RuntimeFieldHandle, Array> Cache = new System.Collections.Generic.Dictionary<RuntimeFieldHandle, Array>();

        /// <summary>RuntimeHelpers.TryEnsureSufficientExecutionStack (only a guard against deep recursion).</summary>
        public static bool TryEnsureSufficientExecutionStack()
        {
            try { RuntimeHelpers.EnsureSufficientExecutionStack(); return true; }
            catch (InsufficientExecutionStackException) { return false; }
        }

        /// <summary>Math.CopySign (f64.copysign).</summary>
        public static double CopySign(double x, double y)
        {
            long bits = (BitConverter.DoubleToInt64Bits(x) & 0x7FFFFFFFFFFFFFFF) | (BitConverter.DoubleToInt64Bits(y) & unchecked((long)0x8000000000000000));
            return BitConverter.Int64BitsToDouble(bits);
        }

        /// <summary>MathF.CopySign (f32.copysign).</summary>
        public static float CopySign(float x, float y)
        {
            int bits = (BitConverter.SingleToInt32Bits(x) & 0x7FFFFFFF) | (BitConverter.SingleToInt32Bits(y) & unchecked((int)0x80000000));
            return BitConverter.Int32BitsToSingle(bits);
        }
    }
}
