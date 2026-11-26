using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;

namespace SlimCs
{
    /// <summary>
    /// IL2CPP only: calls the C++ function behind a method directly. IL2CPP's native MethodInfo starts with
    /// <c>Il2CppMethodPointer methodPointer</c>, and RuntimeMethodHandle.Value is that MethodInfo*.
    /// Generated functions look like <c>R f([T* / Object* this,] args..., const MethodInfo*)</c>.
    /// Works for constructors too (struct ctors construct in place at the destination).
    /// </summary>
    internal abstract unsafe class PtrInvoker : Invoker
    {
        protected readonly IntPtr Fn, Mi;
        protected readonly int Mode; // 0 static, 1 struct this (address), 2 class this, 3 struct ctor, 4 class ctor
        protected readonly Type? Class;

        protected PtrInvoker(IntPtr fn, IntPtr mi, int mode, Type? cls) { Fn = fn; Mi = mi; Mode = mode; Class = cls; }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        protected IntPtr This(byte* s, object?[] r, int op) => Mode == 1 ? (IntPtr)(s + op) : P.ObjPtr(r[op]);
    }

    /// <summary>Frame access with native argument types (reference types travel as IntPtr object pointers).</summary>
    internal static unsafe class P
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static IntPtr ObjPtr(object? o) => Unsafe.As<object?, IntPtr>(ref o);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static object? PtrObj(IntPtr p) => Unsafe.As<IntPtr, object?>(ref p);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static T R<T>(byte* s, object?[] r, int op)
        {
            if (typeof(T) == typeof(IntPtr)) { var p = ObjPtr(r[op]); return Unsafe.As<IntPtr, T>(ref p); }
            return Unsafe.Read<T>(s + op);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void W<T>(byte* s, object?[] r, int op, T value)
        {
            if (typeof(T) == typeof(IntPtr)) { r[op] = PtrObj(Unsafe.As<T, IntPtr>(ref value)); return; }
            if (Unsafe.SizeOf<T>() < sizeof(int)) *(int*)(s + op) = 0;
            Unsafe.Write(s + op, value);
        }
    }

    internal static unsafe class PtrInvokers
    {
        static readonly Dictionary<MethodBase, Invoker?> Cache = new Dictionary<MethodBase, Invoker?>(MemberComparer.Instance);

        public static Invoker? Get(MethodBase m)
        {
            lock (Cache)
            {
                if (Cache.TryGetValue(m, out var inv)) return inv;
                try { inv = Create(m); }
                catch (Exception) { inv = null; }
                Cache[m] = inv;
                return inv;
            }
        }

        /// <summary>Native type used in the C++ signature for a managed type.</summary>
        static Type? Native(Type t)
        {
            if (t.IsByRef || t.IsPointer) return null;
            if (!t.IsValueType) return typeof(IntPtr);
            if (t == typeof(bool)) return typeof(byte);
            if (t == typeof(char)) return typeof(ushort);
            if (t.IsEnum) return Enum.GetUnderlyingType(t);
            return t;
        }

        static Invoker? Create(MethodBase m)
        {
            var dt = m.DeclaringType;
            if (dt == null || m.IsGenericMethodDefinition || m.ContainsGenericParameters || dt.ContainsGenericParameters) return null;
            if (dt.IsInterface || m.IsAbstract) return null;
            // a direct call would bypass virtual dispatch
            if (m is MethodInfo vm && vm.IsVirtual && !vm.IsFinal && !dt.IsSealed && !dt.IsValueType) return null;
            bool isCtor = m is ConstructorInfo;
            if (isCtor && (m.IsStatic || dt.IsAbstract)) return null;

            var args = new List<Type>();
            foreach (var p in m.GetParameters())
            {
                var nt = Native(p.ParameterType);
                if (nt == null) return null;
                args.Add(nt);
            }
            Type ret = isCtor ? typeof(void) : ((MethodInfo)m).ReturnType;
            bool hasRet = ret != typeof(void);
            if (hasRet)
            {
                var nr = Native(ret);
                if (nr == null) return null;
                args.Add(nr);
            }
            int n = m.GetParameters().Length;
            var shapes = hasRet ? PtrInvokerShapes.Funcs : PtrInvokerShapes.Actions;
            if (n >= shapes.Length) return null;

            // the generated function does not run the type's static constructor itself (callers do in IL2CPP)
            RuntimeHelpers.RunClassConstructor(dt.TypeHandle);
            IntPtr mi = m.MethodHandle.Value;
            IntPtr fn = *(IntPtr*)mi; // MethodInfo::methodPointer
            if (fn == IntPtr.Zero) return null;

            int mode = isCtor ? (dt.IsValueType ? 3 : 4) : m.IsStatic ? 0 : dt.IsValueType ? 1 : 2;
            var it = args.Count == 0 ? shapes[n] : shapes[n].MakeGenericType(args.ToArray());
            return (Invoker)Activator.CreateInstance(it, fn, mi, mode, isCtor && !dt.IsValueType ? dt : null)!;
        }
    }
}
