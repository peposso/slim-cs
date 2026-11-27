using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;

namespace SlimCs
{
    /// <summary>
    /// "Reflection + CreateDelegate" interop: at script compile time a typed open delegate is created for the
    /// method and wrapped in a generic Invoker (made with MakeGenericType). No code generation, so it also works
    /// for assemblies loaded later (DLC / hot-patch). On IL2CPP the instantiations run as fully-shared generics.
    /// VM op: CallD invokerIndex n ops... (same operand layout as generated wrappers).
    /// </summary>
    internal abstract unsafe class Invoker
    {
        public abstract void Invoke(byte* s, object?[] r, int* o);
    }

    /// <summary>Typed frame access shared by all invokers.</summary>
    internal static unsafe class V
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static T R<T>(byte* s, object?[] r, int op)
        {
            if (RuntimeHelpers.IsReferenceOrContainsReferences<T>()) return (T)r[op]!;
            return Unsafe.Read<T>(s + op); // bool/char slots hold int 0/1 / code unit: the low bytes are the value
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void W<T>(byte* s, object?[] r, int op, T value)
        {
            if (RuntimeHelpers.IsReferenceOrContainsReferences<T>()) { r[op] = value; return; }
            if (Unsafe.SizeOf<T>() < sizeof(int)) *(int*)(s + op) = 0; // bool/char are read back as int
            Unsafe.Write(s + op, value);
        }
    }

    internal static class DelegateInvokers
    {
        static readonly Dictionary<MethodInfo, Invoker?> Cache = new Dictionary<MethodInfo, Invoker?>(MemberComparer.Instance);

        /// <summary>Null when the shape is unsupported (too many parameters, by-ref, generic, ...).</summary>
        public static Invoker? Get(MethodInfo m)
        {
            lock (Cache)
            {
                if (Cache.TryGetValue(m, out var inv)) return inv;
                try { inv = Create(m); }
                catch (Exception) { inv = null; } // e.g. AOT restrictions: fall back to reflection
                Cache[m] = inv;
                return inv;
            }
        }

        static Invoker? Create(MethodInfo m)
        {
            if (m.IsGenericMethodDefinition || m.ContainsGenericParameters || m.DeclaringType == null) return null;
            var ps = m.GetParameters();
            foreach (var p in ps) if (p.ParameterType.IsByRef || p.ParameterType.IsPointer) return null;
            if (m.ReturnType.IsByRef || m.ReturnType.IsPointer) return null;
            // IL2CPP: an open delegate on a method of a generic interface instantiated over value types returns garbage
            // for struct results (IEnumerator<KeyValuePair<int, int>>.Current; measured on Unity 6000.6). Reflection is correct.
            if (m.DeclaringType.IsInterface && m.DeclaringType.IsGenericType && m.ReturnType.IsValueType && !m.ReturnType.IsPrimitive && !m.ReturnType.IsEnum
                && Array.Exists(m.DeclaringType.GetGenericArguments(), a => a.IsValueType)) return null;
            bool ret = m.ReturnType != typeof(void);
            var types = new List<Type>();
            Type[] delegates, invokers;
            int n;
            if (m.IsStatic || !m.DeclaringType.IsValueType)
            {
                // class instance methods: open instance delegate, self is the first argument
                if (!m.IsStatic) types.Add(m.DeclaringType);
                foreach (var p in ps) types.Add(p.ParameterType);
                n = types.Count;
                delegates = ret ? InvokerShapes.StaticFuncDelegates : InvokerShapes.StaticActionDelegates;
                invokers = ret ? InvokerShapes.StaticFuncInvokers : InvokerShapes.StaticActionInvokers;
            }
            else
            {
                types.Add(m.DeclaringType); // ref TS self
                foreach (var p in ps) types.Add(p.ParameterType);
                n = ps.Length;
                delegates = ret ? InvokerShapes.RefFuncDelegates : InvokerShapes.RefActionDelegates;
                invokers = ret ? InvokerShapes.RefFuncInvokers : InvokerShapes.RefActionInvokers;
            }
            if (n >= delegates.Length) return null;
            if (ret) types.Add(m.ReturnType);
            var args = types.ToArray();
            var dt = args.Length == 0 ? delegates[n] : delegates[n].MakeGenericType(args);
            var it = args.Length == 0 ? invokers[n] : invokers[n].MakeGenericType(args);
            var d = m.CreateDelegate(dt);
            return (Invoker)Activator.CreateInstance(it, d)!;
        }
    }
}
