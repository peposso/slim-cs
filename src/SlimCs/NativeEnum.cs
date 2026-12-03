#if !SLIMCS // IL2CPP only: not read by SlimCs itself (native code paths)
using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;

namespace SlimCs
{
    /// <summary>
    /// IL2CPP: whether a method of a generic type instantiated over value types has its own compiled body. An instantiation
    /// IL2CPP did not compile runs the fully shared body, and every such instantiation of a method has the same
    /// MethodInfo::methodPointer (measured: Dictionary&lt;S1,S1&gt;, &lt;S2,S1&gt;, &lt;int,S2&gt;.Enumerator.MoveNext all one pointer;
    /// Dictionary&lt;int,int&gt; used by the player: its own). So compare with the same method over a sentinel struct nobody uses.
    /// </summary>
    internal static unsafe class Il2CppCode
    {
        struct Sentinel { public long A; }

        static IntPtr Fn(MethodBase m) => *(IntPtr*)m.MethodHandle.Value; // native MethodInfo starts with methodPointer

        public static bool HasOwnCode(MethodBase m)
        {
            try
            {
                var dt = m.DeclaringType;
                if (dt == null || m.IsGenericMethod) return false;
                IntPtr fn = Fn(m);
                if (fn == IntPtr.Zero) return false;
                if (!dt.IsGenericType || !Array.Exists(dt.GetGenericArguments(), a => a.IsValueType)) return true; // shared code is real code
                var args = Array.ConvertAll(dt.GetGenericArguments(), a => a.IsValueType ? typeof(Sentinel) : a);
                var st = dt.GetGenericTypeDefinition().MakeGenericType(args);
                const BindingFlags all = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;
                MethodBase[] cands = m is ConstructorInfo ? st.GetConstructors(all) : st.GetMethods(all);
                foreach (var sm in cands)
                    if (sm.MetadataToken == m.MetadataToken) return Fn(sm) != fn;
                return false;
            }
            catch (Exception) { return false; } // constraints the sentinel does not meet, ...
        }
    }

    /// <summary>
    /// foreach over a collection's struct enumerator with the player's own compiled MoveNext / Current: called through
    /// their method pointers on the box's value (no generic adapter code: those run fully shared unless hinted).
    /// TR: the native return shape of Current (PtrInvokers.RetType). Begin / End go through the plain adapter (once per loop).
    /// </summary>
    internal sealed unsafe class NativeEnum<TR> : EnumAdapter where TR : unmanaged
    {
        readonly EnumAdapter _plain;
        readonly void* _move, _cur;
        readonly IntPtr _moveMi, _curMi;
        readonly bool _isRef;

        public NativeEnum(EnumAdapter plain, MethodInfo move, MethodInfo cur, bool isRef)
        {
            _plain = plain; _isRef = isRef;
            _moveMi = move.MethodHandle.Value; _move = *(void**)_moveMi;
            _curMi = cur.MethodHandle.Value; _cur = *(void**)_curMi;
        }

        public override object Begin(object coll) => _plain.Begin(coll);
        public override void End(object? e) => _plain.End(e);

        public override bool Move(object e) =>
            ((delegate* unmanaged[Cdecl]<void*, IntPtr, byte>)_move)(Unsafe.AsPointer(ref Boxes.Payload(e)), _moveMi) != 0;

        public override void Read(object e, byte* s, object?[] r, int dst)
        {
            TR v = ((delegate* unmanaged[Cdecl]<void*, IntPtr, TR>)_cur)(Unsafe.AsPointer(ref Boxes.Payload(e)), _curMi);
            if (_isRef) { r[dst] = Unsafe.As<TR, object?>(ref v); return; }
            if (sizeof(TR) < 4) *(int*)(s + dst) = 0;
            *(TR*)(s + dst) = v;
        }
    }

    internal static class NativeEnums
    {
        /// <summary>The native adapter when MoveNext, Current and the adapter for Current's shape all have their own code; else null.</summary>
        public static EnumAdapter? Create(EnumAdapter plain, Type enumType, Type elem)
        {
            if (Compiler.IsBoxed(elem)) return null; // a struct with references lives boxed in a reference slot
            var move = enumType.GetMethod("MoveNext", BindingFlags.Public | BindingFlags.Instance, null, Type.EmptyTypes, null);
            var cur = enumType.GetProperty("Current", BindingFlags.Public | BindingFlags.Instance)?.GetGetMethod();
            if (move == null || cur == null || cur.ReturnType != elem || move.ReturnType != typeof(bool)) return null;
            if (!Il2CppCode.HasOwnCode(move) || !Il2CppCode.HasOwnCode(cur)) return null;
            var shape = PtrInvokers.RetType(elem);
            if (shape == null || !shape.IsValueType) return null;
            Type at;
            try { at = typeof(NativeEnum<>).MakeGenericType(shape); } catch (ArgumentException) { return null; }
            if (!Il2CppCode.HasOwnCode(at.GetMethod("Read")!)) return null; // shape not pre-compiled (AotHint.NativeEnum)
            return (EnumAdapter)Activator.CreateInstance(at, plain, move, cur, !elem.IsValueType)!;
        }
    }

    public static partial class AotHint
    {
        /// <summary>Keeps NativeEnum&lt;TR&gt; for a return shape compiled (the common ones are built in).</summary>
        public static unsafe void NativeEnum<TR>() where TR : unmanaged { if (Never) new NativeEnum<TR>(null!, null!, null!, false).Read(null!, null, null!, 0); }

        static void BuiltinNativeEnumHints()
        {
            if (!Never) return;
            NativeEnum<byte>(); NativeEnum<ushort>(); NativeEnum<int>(); NativeEnum<long>(); NativeEnum<float>(); NativeEnum<double>();
            NativeEnum<Abi.F1>(); NativeEnum<Abi.F2>(); NativeEnum<Abi.F3>(); NativeEnum<Abi.F4>();
            NativeEnum<Abi.D1>(); NativeEnum<Abi.D2>(); NativeEnum<Abi.D3>(); NativeEnum<Abi.D4>();
            NativeEnum<Abi.B1>(); NativeEnum<Abi.B2>(); NativeEnum<Abi.B4>(); NativeEnum<Abi.B8>(); NativeEnum<Abi.B12>(); NativeEnum<Abi.B16>();
            NativeEnum<Abi.B20>(); NativeEnum<Abi.B24>(); NativeEnum<Abi.B32>();
        }
    }
}
#endif
