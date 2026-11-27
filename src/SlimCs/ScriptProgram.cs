using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace SlimCs
{
    /// <summary>Value slots live in unmanaged memory so the hot path needs no pinning.</summary>
    internal sealed unsafe class Frame
    {
        public readonly byte* S;
        public readonly object?[] Refs;
        readonly ScriptProgram _owner; // a frame (via its last refs slot) keeps its program's code alive for lambdas
        public Frame(ScriptProgram owner, int vals, int refs, long[] constInit)
        {
            _owner = owner;
            S = (byte*)Marshal.AllocHGlobal(vals); // vals: frame size in bytes
            new Span<byte>(S, vals).Clear();
            constInit.AsSpan().CopyTo(new Span<long>(S, constInit.Length));
            Refs = new object?[refs + 1];
            Refs[refs] = this; // lambda delegates hold Refs: this keeps S (and the program) alive as long as they live
        }
        ~Frame() => Marshal.FreeHGlobal((IntPtr)S);
    }

    /// <summary>Compiled script: bytecode + constants + frame layout.</summary>
    [Unity.IL2CPP.CompilerServices.Il2CppSetOption(Unity.IL2CPP.CompilerServices.Option.NullChecks, false)]
    [Unity.IL2CPP.CompilerServices.Il2CppSetOption(Unity.IL2CPP.CompilerServices.Option.ArrayBoundsChecks, false)]
    public sealed unsafe class ScriptProgram
    {
        readonly int[] _code;
        readonly int* _codePtr; // unmanaged copy of _code (no pinning per call)
        readonly object?[] _pool;
        readonly int _valCount, _refCount;
        readonly int[] _params;
        readonly long[] _constInit;
        Frame? _frame;
        bool _busy;

        internal EhEntry[]? Eh; // exception table; null when the script has no try (plain, faster VM loop)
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
            _codePtr = (int*)Marshal.AllocHGlobal(code.Length * sizeof(int));
            code.AsSpan().CopyTo(new Span<int>(_codePtr, code.Length));
            _pool = pool;
            _valCount = valCount;
            _refCount = refCount;
            ResultType = resultType;
            _params = paramSlots;
        }

        // One frame per program. Re-entrant calls (script -> C# -> same delegate) get a fresh frame.
        // Not safe for concurrent calls from multiple threads (speed over safety; compile one delegate per thread).
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        Frame Rent()
        {
            if (_busy || _frame == null) return RentSlow();
            _busy = true;
            return _frame;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        Frame RentSlow()
        {
            if (_frame == null) { _frame = new Frame(this, _valCount, _refCount, _constInit); _busy = true; return _frame; }
            return new Frame(this, _valCount, _refCount, _constInit);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        void Return(Frame f)
        {
            if (f == _frame) _busy = false;
        }

        ~ScriptProgram() => Marshal.FreeHGlobal((IntPtr)_codePtr);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        void Exec(Frame f)
        {
            // The VM runs on raw pointers whose owners (this, f) free them in finalizers. Every caller reads `this` and `f`
            // after Exec (Get / BoxResult / Return), so both stay reachable for the whole call: no GC.KeepAlive needed
            // (on IL2CPP it cost two out-of-line calls + a class-init check per call).
            try { if (Eh == null) Vm.Exec(_codePtr, f.S, f.Refs, _pool); else Vm.ExecEh(_codePtr, f.S, f.Refs, _pool, 0, Eh); }
            catch { Return(f); throw; }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        static void Set<T>(Frame f, int slot, T value)
        {
            if (RuntimeHelpers.IsReferenceOrContainsReferences<T>()) f.Refs[slot] = value;
            else
            {
                if (Unsafe.SizeOf<T>() < sizeof(int)) *(long*)(f.S + slot) = 0; // bool/char are read as int
                Unsafe.Write(f.S + slot, value);
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        static T Get<T>(Frame f)
        {
            if (RuntimeHelpers.IsReferenceOrContainsReferences<T>()) return (T)f.Refs[0]!;
            return Unsafe.Read<T>(f.S);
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
            if (t == typeof(int)) return *(int*)f.S;
            if (t == typeof(long)) return *(long*)f.S;
            if (t == typeof(float)) return *(float*)f.S;
            if (t == typeof(double)) return *(double*)f.S;
            if (t == typeof(bool)) return *(int*)f.S != 0;
            if (t == typeof(char)) return (char)*(int*)f.S;
            if (t == typeof(string)) return f.Refs[0];
            if (t == typeof(void)) return null;
            if (t.IsEnum) return Enum.ToObject(t, Enum.GetUnderlyingType(t) == typeof(long) ? *(long*)f.S : *(int*)f.S);
            if (t.IsValueType) return Marshal.PtrToStructure((IntPtr)f.S, t);
            return f.Refs[0];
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
                int len = Op.Arity[op] + (op == Op.CallW ? _code[i + 3] : op == Op.CallR || op == Op.CallD ? _code[i + 2] : 0);
                for (int k = 1; k <= len; k++) sb.Append(' ').Append(_code[i + k]);
                sb.AppendLine();
                i += len + 1;
            }
            return sb.ToString();
        }
    }
}
