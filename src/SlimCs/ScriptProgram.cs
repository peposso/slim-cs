using System;
using System.Runtime.CompilerServices;
using System.Threading;

namespace SlimCs
{
    internal sealed class Frame
    {
        public readonly long[] Vals;
        public readonly object?[] Refs;
        public Frame(int vals, int refs, long[] constInit)
        {
            Vals = new long[vals];
            Refs = new object?[refs];
            Array.Copy(constInit, Vals, constInit.Length);
        }
    }

    /// <summary>Compiled script: bytecode + constants + frame layout.</summary>
    public sealed unsafe class ScriptProgram
    {
        readonly int[] _code;
        readonly object?[] _pool;
        readonly int _valCount, _refCount;
        readonly int[] _params;
        readonly long[] _constInit;
        Frame? _cached;

        internal int[] Code => _code;
        internal int ValCount => _valCount;
        internal long[] ConstInit => _constInit;
        internal int[] ParamSlots => _params;

        /// <summary>Static type of the result (typeof(void) when the script produces none).</summary>
        public Type ResultType { get; }

        internal ScriptProgram(int[] code, object?[] pool, int valCount, int refCount, Type resultType, int[] paramSlots, long[] constInit)
        {
            _constInit = constInit;
            _code = code;
            _pool = pool;
            _valCount = valCount;
            _refCount = refCount;
            ResultType = resultType;
            _params = paramSlots;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        Frame Rent() => Interlocked.Exchange(ref _cached, null) ?? new Frame(_valCount, _refCount, _constInit);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        void Return(Frame f) => _cached = f;

        void Exec(Frame f)
        {
            fixed (int* code = _code)
            fixed (long* s = f.Vals)
                Vm.Exec(code, s, f.Refs, _pool);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        static void Set<T>(Frame f, int slot, T value)
        {
            if (RuntimeHelpers.IsReferenceOrContainsReferences<T>()) f.Refs[slot] = value;
            else
            {
                f.Vals[slot] = 0; // sub-64-bit values are read as int
                Unsafe.As<long, T>(ref f.Vals[slot]) = value;
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        static T Get<T>(Frame f)
        {
            if (RuntimeHelpers.IsReferenceOrContainsReferences<T>()) return (T)f.Refs[0]!;
            return Unsafe.As<long, T>(ref f.Vals[0]);
        }

        /// <summary>Runs the script and returns its (boxed) result, or null.</summary>
        public object? Run()
        {
            var f = Rent();
            Exec(f);
            object? r = BoxResult(f);
            Return(f);
            return r;
        }

        object? BoxResult(Frame f)
        {
            var t = ResultType;
            if (t == typeof(int)) return (int)f.Vals[0];
            if (t == typeof(long)) return f.Vals[0];
            if (t == typeof(float)) return Unsafe.As<long, float>(ref f.Vals[0]);
            if (t == typeof(double)) return Unsafe.As<long, double>(ref f.Vals[0]);
            if (t == typeof(bool)) return (int)f.Vals[0] != 0;
            if (t == typeof(char)) return (char)f.Vals[0];
            if (t == typeof(string)) return f.Refs[0];
            return null;
        }

        // ---- delegate targets (instantiated per call-site type arguments; AOT safe) ----

        internal TR Invoke<TR>()
        {
            var f = Rent();
            Exec(f);
            var r = Get<TR>(f);
            Return(f);
            return r;
        }

        internal TR Invoke<T1, TR>(T1 a1)
        {
            var f = Rent();
            Set(f, _params[0], a1);
            Exec(f);
            var r = Get<TR>(f);
            Return(f);
            return r;
        }

        internal TR Invoke<T1, T2, TR>(T1 a1, T2 a2)
        {
            var f = Rent();
            Set(f, _params[0], a1);
            Set(f, _params[1], a2);
            Exec(f);
            var r = Get<TR>(f);
            Return(f);
            return r;
        }

        internal TR Invoke<T1, T2, T3, TR>(T1 a1, T2 a2, T3 a3)
        {
            var f = Rent();
            Set(f, _params[0], a1);
            Set(f, _params[1], a2);
            Set(f, _params[2], a3);
            Exec(f);
            var r = Get<TR>(f);
            Return(f);
            return r;
        }

        internal TR Invoke<T1, T2, T3, T4, TR>(T1 a1, T2 a2, T3 a3, T4 a4)
        {
            var f = Rent();
            Set(f, _params[0], a1);
            Set(f, _params[1], a2);
            Set(f, _params[2], a3);
            Set(f, _params[3], a4);
            Exec(f);
            var r = Get<TR>(f);
            Return(f);
            return r;
        }

        internal void Action()
        {
            var f = Rent();
            Exec(f);
            Return(f);
        }

        internal void Action<T1>(T1 a1)
        {
            var f = Rent();
            Set(f, _params[0], a1);
            Exec(f);
            Return(f);
        }

        internal void Action<T1, T2>(T1 a1, T2 a2)
        {
            var f = Rent();
            Set(f, _params[0], a1);
            Set(f, _params[1], a2);
            Exec(f);
            Return(f);
        }

        internal void Action<T1, T2, T3>(T1 a1, T2 a2, T3 a3)
        {
            var f = Rent();
            Set(f, _params[0], a1);
            Set(f, _params[1], a2);
            Set(f, _params[2], a3);
            Exec(f);
            Return(f);
        }

        internal void Action<T1, T2, T3, T4>(T1 a1, T2 a2, T3 a3, T4 a4)
        {
            var f = Rent();
            Set(f, _params[0], a1);
            Set(f, _params[1], a2);
            Set(f, _params[2], a3);
            Set(f, _params[3], a4);
            Exec(f);
            Return(f);
        }

        /// <summary>Human-readable bytecode listing (for debugging).</summary>
        public string Disassemble()
        {
            var sb = new System.Text.StringBuilder();
            for (int i = 0; i < _code.Length;)
            {
                int op = _code[i];
                sb.Append(i.ToString().PadLeft(4)).Append(": ").Append(Op.Names[op]);
                for (int k = 1; k <= Op.Arity[op]; k++) sb.Append(' ').Append(_code[i + k]);
                sb.AppendLine();
                i += Op.Arity[op] + 1;
            }
            return sb.ToString();
        }
    }
}
