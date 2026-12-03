#if !SLIMCS // .NET / Mono JIT only: not read by SlimCs itself (native code paths)
using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;

namespace SlimCs
{
    /// <summary>
    /// .NET / Mono (JIT) only: constructors called through their managed function pointer (MethodHandle.GetFunctionPointer)
    /// instead of ConstructorInfo.Invoke (which boxes every argument and the result).
    /// A struct is constructed in place: `this` is the destination in the frame. A class instance is made with
    /// RuntimeHelpers.GetUninitializedObject and passed as `this` (the static constructor is run when the invoker is made).
    /// Not used on IL2CPP (MethodHandle.GetFunctionPointer returns the MethodInfo* there; see <see cref="PtrInvokers"/>).
    /// Operands: [destination] [arguments...], as for the other invokers.
    /// </summary>
    internal static unsafe class ManagedCtors
    {
        static readonly Dictionary<ConstructorInfo, Invoker?> Cache = new Dictionary<ConstructorInfo, Invoker?>();
        static readonly Type[] ValueShapes = { typeof(MVC0), typeof(MVC1<>), typeof(MVC2<,>), typeof(MVC3<,,>), typeof(MVC4<,,,>) };
        static readonly Type[] RefShapes = { typeof(MRC0), typeof(MRC1<>), typeof(MRC2<,>), typeof(MRC3<,,>), typeof(MRC4<,,,>) };

        /// <summary>Null when the constructor cannot be called this way (the caller falls back to reflection).</summary>
        public static Invoker? Get(ConstructorInfo c)
        {
            lock (Cache)
            {
                if (Cache.TryGetValue(c, out var inv)) return inv;
                try { inv = Create(c); }
                catch (Exception) { inv = null; }
                Cache[c] = inv;
                return inv;
            }
        }

        static Invoker? Create(ConstructorInfo c)
        {
            var t = c.DeclaringType;
            if (t == null || c.IsStatic || t.IsByRefLike || t.IsAbstract || t.IsArray || t == typeof(string) || typeof(Delegate).IsAssignableFrom(t)
                || t.IsCOMObject || t.ContainsGenericParameters || Nullable.GetUnderlyingType(t) != null) return null;
            var ps = c.GetParameters();
            if (ps.Length >= ValueShapes.Length) return null;
            var args = new Type[ps.Length];
            for (int i = 0; i < ps.Length; i++)
            {
                var pt = ps[i].ParameterType;
                if (pt.IsByRef || pt.IsPointer || PtrInvokers.RefLike(pt)) return null;
                args[i] = pt;
            }
            var handle = c.MethodHandle;
            IntPtr fn = handle.GetFunctionPointer();
            if (fn == handle.Value || fn == IntPtr.Zero) return null; // IL2CPP returns the MethodInfo* itself
            RuntimeHelpers.RunClassConstructor(t.TypeHandle);          // as `new` does (GetUninitializedObject does not)
            var shape = (t.IsValueType ? ValueShapes : RefShapes)[ps.Length];
            var closed = args.Length == 0 ? shape : shape.MakeGenericType(args);
            return (Invoker)Activator.CreateInstance(closed, fn, t)!;
        }
    }

    // struct constructors: this = ref to the destination bytes
    internal sealed unsafe class MVC0 : Invoker
    {
        readonly void* _fn;
        public MVC0(IntPtr fn, Type t) { _fn = (void*)fn; }
        public override void Invoke(byte* s, object?[] r, int* o) => ((delegate*<ref byte, void>)_fn)(ref *(s + o[0]));
    }
    internal sealed unsafe class MVC1<T1> : Invoker
    {
        readonly void* _fn;
        public MVC1(IntPtr fn, Type t) { _fn = (void*)fn; }
        public override void Invoke(byte* s, object?[] r, int* o) => ((delegate*<ref byte, T1, void>)_fn)(ref *(s + o[0]), V.R<T1>(s, r, o[1]));
    }
    internal sealed unsafe class MVC2<T1, T2> : Invoker
    {
        readonly void* _fn;
        public MVC2(IntPtr fn, Type t) { _fn = (void*)fn; }
        public override void Invoke(byte* s, object?[] r, int* o) => ((delegate*<ref byte, T1, T2, void>)_fn)(ref *(s + o[0]), V.R<T1>(s, r, o[1]), V.R<T2>(s, r, o[2]));
    }
    internal sealed unsafe class MVC3<T1, T2, T3> : Invoker
    {
        readonly void* _fn;
        public MVC3(IntPtr fn, Type t) { _fn = (void*)fn; }
        public override void Invoke(byte* s, object?[] r, int* o) =>
            ((delegate*<ref byte, T1, T2, T3, void>)_fn)(ref *(s + o[0]), V.R<T1>(s, r, o[1]), V.R<T2>(s, r, o[2]), V.R<T3>(s, r, o[3]));
    }
    internal sealed unsafe class MVC4<T1, T2, T3, T4> : Invoker
    {
        readonly void* _fn;
        public MVC4(IntPtr fn, Type t) { _fn = (void*)fn; }
        public override void Invoke(byte* s, object?[] r, int* o) =>
            ((delegate*<ref byte, T1, T2, T3, T4, void>)_fn)(ref *(s + o[0]), V.R<T1>(s, r, o[1]), V.R<T2>(s, r, o[2]), V.R<T3>(s, r, o[3]), V.R<T4>(s, r, o[4]));
    }

    // class constructors: this = a new uninitialized instance
    internal sealed unsafe class MRC0 : Invoker
    {
        readonly void* _fn; readonly Type _t;
        public MRC0(IntPtr fn, Type t) { _fn = (void*)fn; _t = t; }
        public override void Invoke(byte* s, object?[] r, int* o)
        {
            object self = RuntimeHelpers.GetUninitializedObject(_t);
            ((delegate*<object, void>)_fn)(self);
            r[o[0]] = self;
        }
    }
    internal sealed unsafe class MRC1<T1> : Invoker
    {
        readonly void* _fn; readonly Type _t;
        public MRC1(IntPtr fn, Type t) { _fn = (void*)fn; _t = t; }
        public override void Invoke(byte* s, object?[] r, int* o)
        {
            object self = RuntimeHelpers.GetUninitializedObject(_t);
            ((delegate*<object, T1, void>)_fn)(self, V.R<T1>(s, r, o[1]));
            r[o[0]] = self;
        }
    }
    internal sealed unsafe class MRC2<T1, T2> : Invoker
    {
        readonly void* _fn; readonly Type _t;
        public MRC2(IntPtr fn, Type t) { _fn = (void*)fn; _t = t; }
        public override void Invoke(byte* s, object?[] r, int* o)
        {
            object self = RuntimeHelpers.GetUninitializedObject(_t);
            ((delegate*<object, T1, T2, void>)_fn)(self, V.R<T1>(s, r, o[1]), V.R<T2>(s, r, o[2]));
            r[o[0]] = self;
        }
    }
    internal sealed unsafe class MRC3<T1, T2, T3> : Invoker
    {
        readonly void* _fn; readonly Type _t;
        public MRC3(IntPtr fn, Type t) { _fn = (void*)fn; _t = t; }
        public override void Invoke(byte* s, object?[] r, int* o)
        {
            object self = RuntimeHelpers.GetUninitializedObject(_t);
            ((delegate*<object, T1, T2, T3, void>)_fn)(self, V.R<T1>(s, r, o[1]), V.R<T2>(s, r, o[2]), V.R<T3>(s, r, o[3]));
            r[o[0]] = self;
        }
    }
    internal sealed unsafe class MRC4<T1, T2, T3, T4> : Invoker
    {
        readonly void* _fn; readonly Type _t;
        public MRC4(IntPtr fn, Type t) { _fn = (void*)fn; _t = t; }
        public override void Invoke(byte* s, object?[] r, int* o)
        {
            object self = RuntimeHelpers.GetUninitializedObject(_t);
            ((delegate*<object, T1, T2, T3, T4, void>)_fn)(self, V.R<T1>(s, r, o[1]), V.R<T2>(s, r, o[2]), V.R<T3>(s, r, o[3]), V.R<T4>(s, r, o[4]));
            r[o[0]] = self;
        }
    }
}
#endif
