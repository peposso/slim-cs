#if !SLIMCS // IL2CPP only: not read by SlimCs itself (native code paths)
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

        // Probe target: IL2CPP compiles Nop to `intptr_t Nop(intptr_t, const MethodInfo*)`. It returns its first argument,
        // which is the struct-return pointer when there is one (Win x64 / SysV callers read the result through RAX);
        // other extra arguments are harmless under the C ABIs (caller cleans up).
        [MethodImpl(MethodImplOptions.NoInlining)] static IntPtr Nop(IntPtr p) => p;
        static IntPtr _nopFn, _nopMi;
        static readonly bool BuiltinHintsNever = false;

        /// <summary>
        /// An invoker instantiation IL2CPP did not pre-compile (no AotHint for its shape) runs as fully-shared generic
        /// code, which throws NotSupportedException at the native call. Call it once against Nop to find out.
        /// </summary>
        static bool Probe(Type it, Type? cls)
        {
            if (_nopFn == IntPtr.Zero)
            {
                if (BuiltinHintsNever) { BuiltinHints.All(); Array2Keep.All(); SpanArgsKeep.All(); CollectionRelaysKeep.All(); } // keeps the common shapes compiled into players
                Nop(IntPtr.Zero);
                _nopMi = typeof(PtrInvokers).GetMethod(nameof(Nop), BindingFlags.NonPublic | BindingFlags.Static)!.MethodHandle.Value;
                _nopFn = *(IntPtr*)_nopMi;
            }
            var probe = (Invoker)Activator.CreateInstance(it, _nopFn, _nopMi, cls)!;
            byte* frame = stackalloc byte[512];
            new Span<byte>(frame, 512).Clear();
            int* ops = stackalloc int[16];
            new Span<int>(ops, 16).Clear();
            try { probe.Invoke(frame, new object?[1], ops); return true; }
            catch (NotSupportedException) { return false; }
        }

        internal static readonly List<string> Missing = new List<string>();

        internal static void ClearCache() { lock (Cache) Cache.Clear(); }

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

        /// <summary>When false, invokers use the exact native types (one instantiation per signature).</summary>
        internal static bool ShareShapes = true;

        static readonly bool SizeOnlyAbi = System.Runtime.InteropServices.RuntimeInformation.IsOSPlatform(System.Runtime.InteropServices.OSPlatform.Windows)
            && System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture == System.Runtime.InteropServices.Architecture.X64;

        /// <summary>
        /// Type used for an argument in the native call. Integers / bool / char / enums / object pointers all travel in
        /// a 64-bit integer register (callees ignore the upper bits), so they share <c>long</c>; structs map to a stand-in
        /// of the same ABI shape (<see cref="Shape"/>).
        /// </summary>
        internal static Type? ArgType(Type t)
        {
            // by-reference value types travel as a frame address; by-reference objects are not supported (the callee
            // would store an object pointer into unmanaged memory the GC does not see)
            if (t.IsByRef) return t.GetElementType()!.IsValueType ? (ShareShapes ? typeof(long) : typeof(IntPtr)) : null;
            if (t.IsPointer) return null;
            if (t.IsByRefLike || IsSpan(t)) return IsSpan(t) && IntPtr.Size == 8 ? (SpanArgs.Size == 24 ? typeof(Abi.B24) : typeof(Abi.B16)) : null; // a span: its bytes (SpanArgs)
            if (!ShareShapes) return Native(t);
            if (!t.IsValueType || t.IsEnum || (t.IsPrimitive && t != typeof(float) && t != typeof(double))) return typeof(long);
            return t.IsPrimitive ? t : Shape(t);
        }

        /// <summary>A ref struct: IsByRefLike, which IL2CPP leaves false; there spans by their definition, others by the compiler's IsByRefLikeAttribute.</summary>
        internal static bool RefLike(Type t) => t.IsByRefLike || t.IsValueType && !t.IsPrimitive && !t.IsEnum && SlimBindings.IsIl2Cpp && !(t is System.Reflection.TypeDelegator) && (IsSpan(t) || HasRefLikeAttribute(t));
        static bool HasRefLikeAttribute(Type t)
        {
            foreach (var a in t.GetCustomAttributesData()) if (a.AttributeType.Name == "IsByRefLikeAttribute") return true;
            return false;
        }
        /// <summary>Span&lt;T&gt; / ReadOnlySpan&lt;T&gt; (IL2CPP's IsByRefLike is false for them).</summary>
        internal static bool IsSpan(Type t) => t.IsGenericType && (t.GetGenericTypeDefinition() == typeof(Span<>) || t.GetGenericTypeDefinition() == typeof(ReadOnlySpan<>));

        /// <summary>Type used for a return value: exact width (the VM writes that many bytes), shared across signedness.</summary>
        internal static Type? RetType(Type t)
        {
            var n = Native(t);
            if (n == null || !ShareShapes) return n;
            if (n == typeof(sbyte)) return typeof(byte);
            if (n == typeof(short)) return typeof(ushort);
            if (n == typeof(uint)) return typeof(int);
            if (n == typeof(ulong) || n == typeof(IntPtr) || n == typeof(UIntPtr)) return typeof(long);
            return n.IsPrimitive ? n : Shape(n);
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

        /// <summary>
        /// Stand-in struct passed exactly like t: HFA of 1-4 floats/doubles -> F/D{n}; otherwise, when t has no
        /// floating-point fields (or the ABI classifies by size only, Win x64) -> B{size}. Else t itself.
        /// </summary>
        internal static Type Shape(Type t)
        {
            if (t.IsExplicitLayout || (t.StructLayoutAttribute is { Pack: > 0 } la && la.Pack < 8)) return t;
            int floats = 0, doubles = 0, others = 0;
            if (!Flatten(t, ref floats, ref doubles, ref others)) return t;
            if (others == 0 && doubles == 0 && floats is >= 1 and <= 4) return Abi("F" + floats) ?? t;
            if (others == 0 && floats == 0 && doubles is >= 1 and <= 4) return Abi("D" + doubles) ?? t;
            if (floats + doubles > 0 && !SizeOnlyAbi) return t;
            return Abi("B" + SlimBindings.SizeOf(t)) ?? t;
        }

        static Type? Abi(string name) => typeof(PtrInvokers).Assembly.GetType("SlimCs.Abi." + name);

        static bool Flatten(Type t, ref int floats, ref int doubles, ref int others)
        {
            foreach (var f in t.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic))
            {
                var ft = f.FieldType;
                if (ft == typeof(float)) floats++;
                else if (ft == typeof(double)) doubles++;
                else if (ft.IsPrimitive || ft.IsEnum || ft.IsPointer) others++;
                else if (ft.IsValueType) { if (ft.IsExplicitLayout || !Flatten(ft, ref floats, ref doubles, ref others)) return false; }
                else return false;
            }
            return true;
        }

        /// <summary>The AotHint call that pre-compiles the invoker m uses (null when m has none).</summary>
        internal static string? HintFor(MethodBase m)
        {
            var it = InvokerType(m);
            if (it == null) return null;
            var name = it.Name.Substring(1, it.Name.IndexOf('`') < 0 ? it.Name.Length - 1 : it.Name.IndexOf('`') - 1);
            var args = it.GetGenericArguments();
            return "SlimCs.AotHint." + name + (args.Length == 0 ? "" : "<" + string.Join(", ", Array.ConvertAll(args, a => a.FullName)) + ">") + "()";
        }

        /// <summary>The closed invoker class for m (no native pointers touched), or null when m cannot be called directly.</summary>
        internal static Type? InvokerType(MethodBase m)
        {
            var dt = m.DeclaringType;
            if (dt == null || m.IsGenericMethodDefinition || m.ContainsGenericParameters || dt.ContainsGenericParameters) return null;
            if (dt.IsInterface || m.IsAbstract) return null;
            if (typeof(Delegate).IsAssignableFrom(dt)) return null; // Invoke is runtime-implemented
            // an instantiation over value types that IL2CPP did not compile has a fully-shared body (arguments by
            // pointer): its method pointer has another signature. Reference-type arguments share normal code.
            // ... unless that instantiation has its own code (the player uses it, or an AotHint): Il2CppCode.HasOwnCode
            if (dt.IsGenericType && Array.Exists(dt.GetGenericArguments(), a => a.IsValueType) && !Il2CppCode.HasOwnCode(m)) return null;
            if (m.IsGenericMethod && Array.Exists(m.GetGenericArguments(), a => a.IsValueType)) return null;
            // a direct call would bypass virtual dispatch
            if (m is MethodInfo vm && vm.IsVirtual && !vm.IsFinal && !dt.IsSealed && !dt.IsValueType) return null;
            bool isCtor = m is ConstructorInfo;
            if (isCtor && (m.IsStatic || dt.IsAbstract)) return null;
            int n = m.GetParameters().Length;
            if (n > 5) return null;

            var args = new List<Type>();
            foreach (var p in m.GetParameters())
            {
                var nt = ArgType(p.ParameterType);
                if (nt == null) return null;
                args.Add(nt);
            }
            Type ret = isCtor ? typeof(void) : ((MethodInfo)m).ReturnType;
            bool hasRet = ret != typeof(void);
            if (hasRet)
            {
                var nr = RetType(ret);
                if (nr == null) return null;
                args.Add(nr);
            }
            // struct ctor == struct instance void method with this = destination address
            var shapes = isCtor ? (dt.IsValueType ? PtrInvokerShapes.PVA : PtrInvokerShapes.PNA)
                : m.IsStatic ? (hasRet ? PtrInvokerShapes.PSF : PtrInvokerShapes.PSA)
                : dt.IsValueType ? (hasRet ? PtrInvokerShapes.PVF : PtrInvokerShapes.PVA)
                : (hasRet ? PtrInvokerShapes.PCF : PtrInvokerShapes.PCA);
            return args.Count == 0 ? shapes[n] : shapes[n].MakeGenericType(args.ToArray());
        }

        static Invoker? Create(MethodBase m)
        {
            var it = InvokerType(m);
            if (it == null) return null;
            var dt = m.DeclaringType!;
            // the generated function does not run the type's static constructor itself (callers do in IL2CPP)
            RuntimeHelpers.RunClassConstructor(dt.TypeHandle);
            IntPtr mi = m.MethodHandle.Value;
            IntPtr fn = *(IntPtr*)mi; // MethodInfo::methodPointer
            if (fn == IntPtr.Zero) return null;
            var cls = m is ConstructorInfo && !dt.IsValueType ? dt : null;
            if (!Probe(it, cls))
            {
                var hint = HintFor(m)!;
                if (!Missing.Contains(hint))
                {
                    Missing.Add(hint);
                    SlimBindings.MissingAotHint?.Invoke(hint + " // " + dt.FullName + "." + m.Name);
                }
                return null;
            }
            return (Invoker)Activator.CreateInstance(it, fn, mi, cls)!;
        }
    }
}

namespace SlimCs
{
    public static partial class AotHint
    {
        /// <summary>
        /// The AotHint call (C# source) that pre-compiles the IL2CPP method-pointer invoker for m, e.g.
        /// <c>SlimCs.AotHint.PSF2&lt;SlimCs.Abi.F3, System.Single, SlimCs.Abi.F3&gt;()</c>; null when m cannot be called directly.
        /// Struct types are replaced by same-ABI stand-ins, so one hint covers every struct of that shape.
        /// </summary>
        public static string? For(System.Reflection.MethodBase m) => PtrInvokers.HintFor(m);
    }
}
#endif
