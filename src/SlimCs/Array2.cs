using System;
using System.Collections;
using System.Collections.Generic;

namespace SlimCs
{
    /// <summary>
    /// A script's two-dimensional array (`T[,]`): `new T[w, h]` is `new Array2&lt;T&gt;(w, h)` and `a[x, y]` its indexer
    /// (Parser.ArraySuffix / ParseNew, Compiler.ResolveType). Row-major like C#'s: foreach runs over a[0, 0], a[0, 1], ...
    /// A script class element is erased (Array2&lt;ScriptObject&gt;) and remembered by its type (ScriptGenericType).
    /// </summary>
    public sealed class Array2<T> : IEnumerable<T>
    {
        public readonly T[] Data; // a[x, y] at x * height + y
        readonly int _w, _h;

        public Array2(int length0, int length1)
        {
            if (length0 < 0 || length1 < 0) throw new OverflowException("Arithmetic operation resulted in an overflow.");
            _w = length0; _h = length1;
            Data = new T[checked(length0 * length1)];
        }

        public T this[int x, int y]
        {
            get
            {
                if ((uint)x >= (uint)_w || (uint)y >= (uint)_h) throw new IndexOutOfRangeException();
                return Data[x * _h + y];
            }
            set
            {
                if ((uint)x >= (uint)_w || (uint)y >= (uint)_h) throw new IndexOutOfRangeException();
                Data[x * _h + y] = value;
            }
        }

        public int Length => Data.Length;
        public int Rank => 2;
        public int GetLength(int dimension) => dimension == 0 ? _w : dimension == 1 ? _h : throw new IndexOutOfRangeException();
        public int GetLowerBound(int dimension) => dimension == 0 || dimension == 1 ? 0 : throw new IndexOutOfRangeException();
        public int GetUpperBound(int dimension) => GetLength(dimension) - 1;

        public IEnumerator<T> GetEnumerator() => ((IEnumerable<T>)Data).GetEnumerator();
        IEnumerator IEnumerable.GetEnumerator() => Data.GetEnumerator();
    }

    /// <summary>Never runs (PtrInvokers): keeps Array2 over the common value types compiled into IL2CPP players.</summary>
    internal static class Array2Keep
    {
        static void Use<T>() { var a = new Array2<T>(1, 1); a[0, 0] = a[0, 0]; a.GetLength(0); a.GetEnumerator(); }
        public static void All()
        {
            Use<int>(); Use<long>(); Use<float>(); Use<double>(); Use<bool>(); Use<byte>(); Use<char>(); Use<short>(); Use<object>();
        }
    }
}
