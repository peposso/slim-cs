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
        // void*, not IntPtr: IntPtr -> function pointer goes through IntPtr.op_Explicit (a cross-TU call on IL2CPP)
        protected readonly void* Fn;
        protected readonly IntPtr Mi;
        protected readonly Type? Class; // PN (class ctor) only

        protected PtrInvoker(IntPtr fn, IntPtr mi, Type? cls) { Fn = (void*)fn; Mi = mi; Class = cls; }
    }

    internal static class P
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static IntPtr ObjPtr(object? o) => Unsafe.As<object?, IntPtr>(ref o);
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
            if (n > 5) return null;

            // the generated function does not run the type's static constructor itself (callers do in IL2CPP)
            RuntimeHelpers.RunClassConstructor(dt.TypeHandle);
            IntPtr mi = m.MethodHandle.Value;
            IntPtr fn = *(IntPtr*)mi; // MethodInfo::methodPointer
            if (fn == IntPtr.Zero) return null;

            // struct ctor == struct instance void method with this = destination address
            var shapes2 = isCtor ? (dt.IsValueType ? PtrInvokerShapes.PVA : PtrInvokerShapes.PNA)
                : m.IsStatic ? (hasRet ? PtrInvokerShapes.PSF : PtrInvokerShapes.PSA)
                : dt.IsValueType ? (hasRet ? PtrInvokerShapes.PVF : PtrInvokerShapes.PVA)
                : (hasRet ? PtrInvokerShapes.PCF : PtrInvokerShapes.PCA);
            var it = args.Count == 0 ? shapes2[n] : shapes2[n].MakeGenericType(args.ToArray());
            return (Invoker)Activator.CreateInstance(it, fn, mi, isCtor && !dt.IsValueType ? dt : null)!;
        }
    }
}
