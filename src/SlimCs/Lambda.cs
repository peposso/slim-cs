using System;
using System.Reflection;
using System.Runtime.CompilerServices;

namespace SlimCs
{
    /// <summary>
    /// A compiled lambda: its code lives inside the enclosing program's code (from <see cref="Entry"/> to a Ret) and it
    /// runs on the enclosing frame, so captured locals are plain slots (captured by reference, like one shared closure).
    /// Its parameters / locals / temps sit in a frame region no outer code uses.
    /// </summary>
    internal sealed class LambdaInfo
    {
        public Type DelegateType = null!;
        public int Entry;
        public int[] ParamSlots = Array.Empty<int>(); // value offset or refs index, by parameter type
        public int ResultSlot;                       // value offset or refs index, by result type
        public Type[] ParamTypes = Type.EmptyTypes;
        public Type ReturnType = typeof(void);
        public EhEntry[]? Eh;                         // the program's exception table (null: no try anywhere)

        Type? _closed;
        MethodInfo? _invoke;

        public unsafe Delegate Create(int* code, byte* s, object?[] refs, object?[] pool)
        {
            if (_closed == null)
            {
                bool ret = ReturnType != typeof(void);
                int n = ParamTypes.Length;
                var open = ret ? LamShapes.F[n] : LamShapes.A[n];
                var args = ret ? Append(ParamTypes, ReturnType) : ParamTypes;
                _closed = args.Length == 0 ? open : open.MakeGenericType(args);
                _invoke = _closed.GetMethod("Invoke")!;
            }
            var lam = (Lam)Activator.CreateInstance(_closed)!;
            lam.Code = code; lam.S = s; lam.Refs = refs; lam.Pool = pool; lam.Entry = Entry; lam.P = ParamSlots; lam.R = ResultSlot; lam.Eh = Eh;
            return Delegate.CreateDelegate(DelegateType, lam, _invoke!);
        }

        static Type[] Append(Type[] a, Type b)
        {
            var r = new Type[a.Length + 1];
            a.CopyTo(r, 0);
            r[a.Length] = b;
            return r;
        }
    }

    /// <summary>Delegate target: writes the arguments into the lambda's parameter slots and runs its code.</summary>
    internal abstract unsafe class Lam
    {
        public int* Code; public byte* S; public object?[] Refs = null!; public object?[] Pool = null!; // Refs keeps the frame (and program) alive
        public int Entry; public int[] P = null!; public int R; public EhEntry[]? Eh;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        protected void W<T>(int slot, T v)
        {
            if (RuntimeHelpers.IsReferenceOrContainsReferences<T>()) Refs[slot] = v;
            else
            {
                if (Unsafe.SizeOf<T>() < sizeof(int)) *(long*)(S + slot) = 0; // bool/char are read as int
                Unsafe.Write(S + slot, v);
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        protected T Rd<T>() => RuntimeHelpers.IsReferenceOrContainsReferences<T>() ? (T)Refs[R]! : Unsafe.Read<T>(S + R);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        protected void Run() { if (Eh == null) Vm.Exec(Code, S, Refs, Pool, Entry); else Vm.ExecEh(Code, S, Refs, Pool, Entry, Eh); }
    }

    internal sealed class LamA0 : Lam { public void Invoke() => Run(); }
    internal sealed class LamA1<T1> : Lam { public void Invoke(T1 a1) { W(P[0], a1); Run(); } }
    internal sealed class LamA2<T1, T2> : Lam { public void Invoke(T1 a1, T2 a2) { W(P[0], a1); W(P[1], a2); Run(); } }
    internal sealed class LamA3<T1, T2, T3> : Lam { public void Invoke(T1 a1, T2 a2, T3 a3) { W(P[0], a1); W(P[1], a2); W(P[2], a3); Run(); } }
    internal sealed class LamA4<T1, T2, T3, T4> : Lam { public void Invoke(T1 a1, T2 a2, T3 a3, T4 a4) { W(P[0], a1); W(P[1], a2); W(P[2], a3); W(P[3], a4); Run(); } }
    internal sealed class LamF0<TR> : Lam { public TR Invoke() { Run(); return Rd<TR>(); } }
    internal sealed class LamF1<T1, TR> : Lam { public TR Invoke(T1 a1) { W(P[0], a1); Run(); return Rd<TR>(); } }
    internal sealed class LamF2<T1, T2, TR> : Lam { public TR Invoke(T1 a1, T2 a2) { W(P[0], a1); W(P[1], a2); Run(); return Rd<TR>(); } }
    internal sealed class LamF3<T1, T2, T3, TR> : Lam { public TR Invoke(T1 a1, T2 a2, T3 a3) { W(P[0], a1); W(P[1], a2); W(P[2], a3); Run(); return Rd<TR>(); } }
    internal sealed class LamF4<T1, T2, T3, T4, TR> : Lam { public TR Invoke(T1 a1, T2 a2, T3 a3, T4 a4) { W(P[0], a1); W(P[1], a2); W(P[2], a3); W(P[3], a4); Run(); return Rd<TR>(); } }

    internal static class LamShapes
    {
        public static readonly Type[] A = { typeof(LamA0), typeof(LamA1<>), typeof(LamA2<,>), typeof(LamA3<,,>), typeof(LamA4<,,,>) };
        public static readonly Type[] F = { typeof(LamF0<>), typeof(LamF1<,>), typeof(LamF2<,,>), typeof(LamF3<,,,>), typeof(LamF4<,,,,>) };
    }

    public static partial class AotHint
    {
        /// <summary>Pre-compiles the lambda target for a delegate (T1, ...) -> TR on IL2CPP (else it runs as fully-shared generic code).</summary>
        public static void LambdaF0<TR>() { if (Never) new LamF0<TR>().Invoke(); }
        public static void LambdaF4<T1, T2, T3, T4, TR>() { if (Never) new LamF4<T1, T2, T3, T4, TR>().Invoke(default!, default!, default!, default!); }
        public static void LambdaA3<T1, T2, T3>() { if (Never) new LamA3<T1, T2, T3>().Invoke(default!, default!, default!); }
        public static void LambdaA4<T1, T2, T3, T4>() { if (Never) new LamA4<T1, T2, T3, T4>().Invoke(default!, default!, default!, default!); }
        public static void LambdaF1<T1, TR>() { if (Never) new LamF1<T1, TR>().Invoke(default!); }
        public static void LambdaF2<T1, T2, TR>() { if (Never) new LamF2<T1, T2, TR>().Invoke(default!, default!); }
        public static void LambdaF3<T1, T2, T3, TR>() { if (Never) new LamF3<T1, T2, T3, TR>().Invoke(default!, default!, default!); }
        public static void LambdaA1<T1>() { if (Never) new LamA1<T1>().Invoke(default!); }
        public static void LambdaA2<T1, T2>() { if (Never) new LamA2<T1, T2>().Invoke(default!, default!); }
    }
}
