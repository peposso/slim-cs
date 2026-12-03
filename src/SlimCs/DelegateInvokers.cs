#if !SLIMCS // the runtime: not read by SlimCs itself (a script compiler uses the host's)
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

    /// <summary>
    /// Typed frame access shared by all invokers. References go through RefSlot without a cast: on IL2CPP the invokers
    /// run as shared generic code, where `(T)r[op]` is a Castclass with a runtime generic-context lookup and `r[op] = v`
    /// an array element type check, per argument (the compiler already checked the types).
    /// </summary>
    [Unity.IL2CPP.CompilerServices.Il2CppSetOption(Unity.IL2CPP.CompilerServices.Option.NullChecks, false)]
    [Unity.IL2CPP.CompilerServices.Il2CppSetOption(Unity.IL2CPP.CompilerServices.Option.ArrayBoundsChecks, false)]
    internal static unsafe class V
    {
        /// <summary>T is a reference type (a pointer-sized type whose default is null; constant per instantiation).</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        static bool IsObj<T>() => RuntimeHelpers.IsReferenceOrContainsReferences<T>() && Unsafe.SizeOf<T>() == sizeof(IntPtr) && default(T) == null;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static T R<T>(byte* s, object?[] r, int op)
        {
            if (IsObj<T>()) { object? o = Unsafe.As<RefSlot[]>(r)[op].V; return Unsafe.As<object?, T>(ref o); }
            if (RuntimeHelpers.IsReferenceOrContainsReferences<T>()) return (T)r[op]!; // a struct with references: boxed
            return Unsafe.Read<T>(s + op); // bool/char slots hold int 0/1 / code unit: the low bytes are the value
        }

        /// <summary>A struct receiver: its value slot, or (a struct with references, held boxed) the box's payload, so a method
        /// changing its receiver changes the box, as reflection does.</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static ref T Self<T>(byte* s, object?[] r, int op)
        {
            if (RuntimeHelpers.IsReferenceOrContainsReferences<T>()) return ref Unsafe.As<byte, T>(ref Boxes.Payload(r[op]!));
            return ref Unsafe.AsRef<T>(s + op);
        }

        /// <summary>A by-ref argument: the variable's own slot (a value slot, or the reference slot reinterpreted).</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static ref T Ref<T>(byte* s, object?[] r, int op)
        {
            if (RuntimeHelpers.IsReferenceOrContainsReferences<T>()) return ref Unsafe.As<object?, T>(ref r[op]);
            // bool/char live in int slots: clear the high bytes the callee does not write
            if (Unsafe.SizeOf<T>() == 1) *(int*)(s + op) &= 0xFF;
            else if (Unsafe.SizeOf<T>() == 2) *(int*)(s + op) &= 0xFFFF;
            return ref Unsafe.AsRef<T>(s + op);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void W<T>(byte* s, object?[] r, int op, T value)
        {
            if (IsObj<T>()) { Unsafe.As<RefSlot[]>(r)[op].V = Unsafe.As<T, object?>(ref value); return; }
            if (RuntimeHelpers.IsReferenceOrContainsReferences<T>()) { r[op] = value; return; }
            if (Unsafe.SizeOf<T>() < sizeof(int)) *(int*)(s + op) = 0; // bool/char are read back as int
            Unsafe.Write(s + op, value);
        }
    }

    /// <summary>foreach over a collection (EnumBegin / EnumMove / EnumCur / EnumEnd), made per type with MakeGenericType.</summary>
    internal abstract unsafe class EnumAdapter
    {
        public abstract object Begin(object coll);
        public abstract bool Move(object e);
        public abstract void Read(object e, byte* s, object?[] r, int dst);
        public abstract void End(object? e);
    }

    /// <summary>Through IEnumerable&lt;T&gt; / IEnumerator&lt;T&gt;.</summary>
    internal sealed unsafe class IfaceEnum<T> : EnumAdapter
    {
        public override object Begin(object coll) => ((System.Collections.Generic.IEnumerable<T>)coll).GetEnumerator();
        public override bool Move(object e) => Unsafe.As<System.Collections.IEnumerator>(e).MoveNext();
        public override void Read(object e, byte* s, object?[] r, int dst) => V.W(s, r, dst, Unsafe.As<System.Collections.Generic.IEnumerator<T>>(e).Current);
        public override void End(object? e) => (e as IDisposable)?.Dispose();
    }

    /// <summary>
    /// The collection's own struct enumerator (List&lt;T&gt;.Enumerator, Dictionary&lt;K,V&gt;.Enumerator): boxed once, its
    /// MoveNext / Current called on the box's value in place (constrained calls: no interface dispatch, no copies).
    /// </summary>
    internal sealed unsafe class StructEnum<TEnum, T> : EnumAdapter where TEnum : struct, System.Collections.Generic.IEnumerator<T>
    {
        readonly Func<object, TEnum> _begin;
        object? _free; // the box of the last loop that ended: the next Begin writes its enumerator into it (docs/PERF_NOTES.md (GC P0-2))
        public StructEnum(Func<object, TEnum> begin) => _begin = begin;
        public override object Begin(object coll)
        {
            // a loop inside a loop (or another thread) finds none and boxes its own
            var box = System.Threading.Interlocked.Exchange(ref _free, null) ?? (object)default(TEnum);
            Unsafe.As<byte, TEnum>(ref Boxes.Payload(box)) = _begin(coll);
            return box;
        }
        // the box's value in place (no Unbox type check: the box is the one Begin made)
        public override bool Move(object e) => Unsafe.As<byte, TEnum>(ref Boxes.Payload(e)).MoveNext();
        public override void Read(object e, byte* s, object?[] r, int dst) => V.W(s, r, dst, Unsafe.As<byte, TEnum>(ref Boxes.Payload(e)).Current);
        public override void End(object? e)
        {
            if (e == null) return;
            ref var en = ref Unsafe.As<byte, TEnum>(ref Boxes.Payload(e));
            en.Dispose();
            en = default; // do not keep the collection alive through the pooled box
            _free = e;
        }
    }

    /// <summary>coll.GetEnumerator() boxed (once per loop), typed: the hot StructEnum methods do not depend on the collection type.</summary>
    internal static class EnumBegin<TColl, TEnum> where TColl : class where TEnum : struct
    {
        public static Func<object, TEnum> Make(System.Reflection.MethodInfo getEnumerator)
        {
            var get = (Func<TColl, TEnum>)getEnumerator.CreateDelegate(typeof(Func<TColl, TEnum>));
            return coll => get(Unsafe.As<TColl>(coll));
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
            // by ref: only the last parameter, of a static or class-instance method (LF / LA shapes)
            bool lastRef = ps.Length > 0 && ps[ps.Length - 1].ParameterType.IsByRef && (m.IsStatic || !m.DeclaringType.IsValueType);
            for (int i = 0; i < ps.Length; i++)
            {
                var pt = ps[i].ParameterType;
                if (pt.IsPointer || (pt.IsByRef && !(lastRef && i == ps.Length - 1))) return null;
            }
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
                foreach (var p in ps) types.Add(p.ParameterType.IsByRef ? p.ParameterType.GetElementType()! : p.ParameterType);
                n = types.Count;
                delegates = lastRef ? (ret ? InvokerShapes.LastRefFuncDelegates : InvokerShapes.LastRefActionDelegates)!
                    : ret ? InvokerShapes.StaticFuncDelegates : InvokerShapes.StaticActionDelegates;
                invokers = lastRef ? (ret ? InvokerShapes.LastRefFuncInvokers : InvokerShapes.LastRefActionInvokers)!
                    : ret ? InvokerShapes.StaticFuncInvokers : InvokerShapes.StaticActionInvokers;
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

namespace SlimCs
{
    public static partial class AotHint
    {
        /// <summary>Makes IL2CPP compile the foreach adapters of element type T specialized (call from player code; never runs).</summary>
        public static unsafe void Enum<T>() { if (Never) { new IfaceEnum<T>().Move(null!); } }

        /// <summary>The same for a collection's struct enumerator (UseStructEnumerators).</summary>
        public static unsafe void StructEnum<TColl, TEnum, T>() where TColl : class where TEnum : struct, System.Collections.Generic.IEnumerator<T>
        {
            if (Never) { new StructEnum<TEnum, T>(null!).Move(null!); EnumBegin<TColl, TEnum>.Make(null!); }
        }

        /// <summary>
        /// Common collections, compiled specialized into every player that has SlimCs (IL2CPP compiles this method; it never runs).
        /// Without a hint the adapters run as fully shared generic code: Dictionary&lt;int, int&gt; + List&lt;int&gt; foreach on IL2CPP
        /// 7.8 ms vs 2.7 ms hinted (200k elements). Add AotHint.StructEnum / Enum calls for other element types.
        /// </summary>
        static void BuiltinEnumHints()
        {
            if (!Never) return;
            StructEnum<System.Collections.Generic.List<int>, System.Collections.Generic.List<int>.Enumerator, int>();
            StructEnum<System.Collections.Generic.List<long>, System.Collections.Generic.List<long>.Enumerator, long>();
            StructEnum<System.Collections.Generic.List<float>, System.Collections.Generic.List<float>.Enumerator, float>();
            StructEnum<System.Collections.Generic.List<double>, System.Collections.Generic.List<double>.Enumerator, double>();
            StructEnum<System.Collections.Generic.List<bool>, System.Collections.Generic.List<bool>.Enumerator, bool>();
            StructEnum<System.Collections.Generic.List<string>, System.Collections.Generic.List<string>.Enumerator, string>();
            StructEnum<System.Collections.Generic.List<object>, System.Collections.Generic.List<object>.Enumerator, object>();
            StructEnum<System.Collections.Generic.Dictionary<int, int>, System.Collections.Generic.Dictionary<int, int>.Enumerator, System.Collections.Generic.KeyValuePair<int, int>>();
            StructEnum<System.Collections.Generic.Dictionary<int, float>, System.Collections.Generic.Dictionary<int, float>.Enumerator, System.Collections.Generic.KeyValuePair<int, float>>();
            StructEnum<System.Collections.Generic.Dictionary<int, string>, System.Collections.Generic.Dictionary<int, string>.Enumerator, System.Collections.Generic.KeyValuePair<int, string>>();
            StructEnum<System.Collections.Generic.Dictionary<int, object>, System.Collections.Generic.Dictionary<int, object>.Enumerator, System.Collections.Generic.KeyValuePair<int, object>>();
            StructEnum<System.Collections.Generic.Dictionary<string, int>, System.Collections.Generic.Dictionary<string, int>.Enumerator, System.Collections.Generic.KeyValuePair<string, int>>();
            StructEnum<System.Collections.Generic.Dictionary<string, float>, System.Collections.Generic.Dictionary<string, float>.Enumerator, System.Collections.Generic.KeyValuePair<string, float>>();
            StructEnum<System.Collections.Generic.Dictionary<string, string>, System.Collections.Generic.Dictionary<string, string>.Enumerator, System.Collections.Generic.KeyValuePair<string, string>>();
            StructEnum<System.Collections.Generic.Dictionary<string, object>, System.Collections.Generic.Dictionary<string, object>.Enumerator, System.Collections.Generic.KeyValuePair<string, object>>();
            StructEnum<System.Collections.Generic.Dictionary<int, int>.KeyCollection, System.Collections.Generic.Dictionary<int, int>.KeyCollection.Enumerator, int>();
            StructEnum<System.Collections.Generic.Dictionary<int, int>.ValueCollection, System.Collections.Generic.Dictionary<int, int>.ValueCollection.Enumerator, int>();
            StructEnum<System.Collections.Generic.Dictionary<string, int>.KeyCollection, System.Collections.Generic.Dictionary<string, int>.KeyCollection.Enumerator, string>();
            StructEnum<System.Collections.Generic.Dictionary<string, int>.ValueCollection, System.Collections.Generic.Dictionary<string, int>.ValueCollection.Enumerator, int>();
            StructEnum<System.Collections.Generic.HashSet<int>, System.Collections.Generic.HashSet<int>.Enumerator, int>();
            StructEnum<System.Collections.Generic.HashSet<string>, System.Collections.Generic.HashSet<string>.Enumerator, string>();
            Enum<int>(); Enum<long>(); Enum<float>(); Enum<double>(); Enum<bool>(); Enum<string>(); Enum<object>();
            Enum<System.Collections.Generic.KeyValuePair<int, int>>(); Enum<System.Collections.Generic.KeyValuePair<string, int>>();
            Enum<System.Collections.Generic.KeyValuePair<string, string>>(); Enum<System.Collections.Generic.KeyValuePair<string, object>>();
        }
    }
}
#endif
