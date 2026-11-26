using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.InteropServices;

namespace SlimCs
{
    /// <summary>
    /// Registry of fast C# wrappers (usually emitted by SlimCs.Generator) and struct layouts.
    /// Wrapper ABI: <c>static void W(byte* frame, object?[] refs, int* operands)</c>; operands are
    /// [result?][receiver?][args...] as byte offsets (value types) or refs[] indices (reference types).
    /// Struct receivers are passed by address, so mutating calls on locals persist.
    /// Register everything at startup (not thread-safe).
    /// </summary>
    public static unsafe class SlimBindings
    {
        // keyed by metadata identity: MethodInfo equality also compares ReflectedType (derived vs declaring type)
        internal static readonly Dictionary<MethodBase, IntPtr> Wrappers = new Dictionary<MethodBase, IntPtr>(MemberComparer.Instance);
        internal static readonly Dictionary<(FieldInfo, bool), IntPtr> FieldWrappers = new Dictionary<(FieldInfo, bool), IntPtr>(FieldKeyComparer.Instance);
        internal static readonly Dictionary<Type, (int Size, Dictionary<string, int> Offsets)> Layouts = new Dictionary<Type, (int, Dictionary<string, int>)>();
        internal static readonly Dictionary<string, Type> Types = new Dictionary<string, Type>();

        /// <summary>Use generated wrappers when registered (default). Turn off to force the delegate strategy.</summary>
        public static bool UseGeneratedWrappers = true;

        /// <summary>Methods without a generated wrapper: typed delegate invoker (default) instead of reflection.</summary>
        public static bool UseDelegateInvokers = true;

        /// <summary>
        /// IL2CPP players only: call members without a generated wrapper through their native method pointer
        /// (MethodInfo::methodPointer). Set it from Unity under <c>#if ENABLE_IL2CPP &amp;&amp; !UNITY_EDITOR</c>.
        /// Never enable on CoreCLR/Mono (the pointer is not a C function there).
        /// </summary>
        public static bool UseIl2CppMethodPointers = false;

        /// <summary>
        /// Method-pointer invokers share instantiations across types with the same C ABI shape (structs -> SlimCs.Abi
        /// stand-ins, integers/objects -> long). One AotHint then covers e.g. every 3-float struct; see <see cref="AotHint.For"/>.
        /// </summary>
        /// <summary>
        /// Called (at compile time, once per method) when an IL2CPP method-pointer invoker was not pre-compiled, so the call
        /// falls back to a slow path. The argument is the C# hint that fixes it, e.g. <c>SlimCs.AotHint.PSF3&lt;...&gt;()</c>;
        /// put it in a method compiled into the player (it never has to run). In Unity: <c>SlimBindings.MissingAotHint = h =&gt; Debug.LogWarning(h);</c>
        /// </summary>
        public static Action<string>? MissingAotHint;

        /// <summary>Every missing hint reported so far (distinct, in order). Handy to dump after a play session.</summary>
        public static IReadOnlyList<string> MissingAotHints => PtrInvokers.Missing;

        public static bool ShareInvokerShapes { get => PtrInvokers.ShareShapes; set { if (PtrInvokers.ShareShapes != value) { PtrInvokers.ShareShapes = value; PtrInvokers.ClearCache(); } } }

        public static void Register(MethodBase method, delegate*<byte*, object?[], int*, void> wrapper)
        {
            if (method == null) throw new ArgumentNullException(nameof(method));
            Wrappers[method] = (IntPtr)wrapper;
        }

        /// <summary>Field getter (operands: [result][receiver?]) or setter (operands: [receiver?][value]).</summary>
        public static void RegisterField(FieldInfo field, bool setter, delegate*<byte*, object?[], int*, void> wrapper)
        {
            if (field == null) throw new ArgumentNullException(nameof(field));
            FieldWrappers[(field, setter)] = (IntPtr)wrapper;
        }

        /// <summary>Exact size and field offsets of an unmanaged struct (Marshal.SizeOf/OffsetOf are wrong for bool fields).</summary>
        public static void RegisterLayout(Type type, int size, params (string Field, int Offset)[] fields)
        {
            var d = new Dictionary<string, int>();
            foreach (var (f, o) in fields) d[f] = o;
            Layouts[type] = (size, d);
            RegisterType(type);
        }

        /// <summary>Makes a type resolvable by its simple and full name without a `using`.</summary>
        public static void RegisterType(Type type)
        {
            Types[type.Name] = type;
            if (type.FullName != null) Types[type.FullName] = type;
        }

        internal static int SizeOf(Type t) => Layouts.TryGetValue(t, out var l) ? l.Size : Marshal.SizeOf(t);

        internal static int OffsetOf(Type t, FieldInfo f) =>
            Layouts.TryGetValue(t, out var l) && l.Offsets.TryGetValue(f.Name, out var o) ? o : (int)Marshal.OffsetOf(t, f.Name);
    }

    internal sealed class MemberComparer : IEqualityComparer<MemberInfo>
    {
        public static readonly MemberComparer Instance = new MemberComparer();
        public bool Equals(MemberInfo? a, MemberInfo? b) =>
            ReferenceEquals(a, b) || (a != null && b != null && a.MetadataToken == b.MetadataToken && a.Module == b.Module && a.DeclaringType == b.DeclaringType
                && SameMethodArgs(a, b));

        // instantiations of one generic method share a token: compare their type arguments too
        static bool SameMethodArgs(MemberInfo a, MemberInfo b)
        {
            bool ga = a is MethodInfo ma && ma.IsGenericMethod, gb = b is MethodInfo mb && mb.IsGenericMethod;
            if (!ga && !gb) return true;
            if (ga != gb) return false;
            var x = ((MethodInfo)a).GetGenericArguments(); var y = ((MethodInfo)b).GetGenericArguments();
            if (x.Length != y.Length) return false;
            for (int i = 0; i < x.Length; i++) if (x[i] != y[i]) return false;
            return true;
        }
        public int GetHashCode(MemberInfo m) => m.MetadataToken;
    }

    internal sealed class FieldKeyComparer : IEqualityComparer<(FieldInfo, bool)>
    {
        public static readonly FieldKeyComparer Instance = new FieldKeyComparer();
        public bool Equals((FieldInfo, bool) a, (FieldInfo, bool) b) => a.Item2 == b.Item2 && MemberComparer.Instance.Equals(a.Item1, b.Item1);
        public int GetHashCode((FieldInfo, bool) k) => k.Item1.MetadataToken * 2 + (k.Item2 ? 1 : 0);
    }

    internal enum SiteKind { Method, Ctor, FieldGet, FieldSet, PropertyGet, PropertySet }

    /// <summary>Slow path for members without a generated wrapper: boxes through reflection.</summary>
    internal sealed class CallSite
    {
        public SiteKind Kind;
        public MethodBase? Method;
        public FieldInfo? Field;
        public Type? ResultType;   // null: no result operand
        public Type? ReceiverType; // null: static
        public Type[] ArgTypes = Type.EmptyTypes;
    }

    internal static unsafe class Interop
    {
        public static void Invoke(CallSite site, byte* s, object?[] refs, int* o)
        {
            int k = 0;
            int resOp = site.ResultType != null ? o[k++] : -1;
            int recvOp = site.ReceiverType != null ? o[k++] : -1;
            object? recv = site.ReceiverType != null ? Read(site.ReceiverType, s, refs, recvOp) : null;
            var args = site.ArgTypes.Length == 0 ? Array.Empty<object?>() : new object?[site.ArgTypes.Length];
            int argBase = k;
            for (int i = 0; i < args.Length; i++) args[i] = Read(Elem(site.ArgTypes[i]), s, refs, o[k++]);
            object? result = null;
            switch (site.Kind)
            {
                case SiteKind.Method: result = site.Method!.Invoke(recv, args); break;
                case SiteKind.Ctor: result = ((ConstructorInfo)site.Method!).Invoke(args); break;
                case SiteKind.FieldGet: result = site.Field!.GetValue(recv); break;
                case SiteKind.FieldSet: site.Field!.SetValue(recv, args[0]); break;
                case SiteKind.PropertyGet: result = site.Method!.Invoke(recv, null); break;
                case SiteKind.PropertySet: site.Method!.Invoke(recv, args); break;
            }
            // struct receivers were boxed: write the (possibly mutated) copy back
            if (site.ReceiverType != null && site.ReceiverType.IsValueType) Write(site.ReceiverType, recv, s, refs, recvOp);
            if (resOp >= 0) Write(site.ResultType!, result, s, refs, resOp);
            // ref / out arguments: copy back from the argument array
            for (int i = 0; i < args.Length; i++)
                if (site.ArgTypes[i].IsByRef) Write(Elem(site.ArgTypes[i]), args[i], s, refs, o[argBase + i]);
        }

        static Type Elem(Type t) => t.IsByRef ? t.GetElementType()! : t;

        static object? Read(Type t, byte* s, object?[] refs, int op)
        {
            if (!t.IsValueType) return refs[op];
            byte* p = s + op;
            if (t.IsEnum) return Enum.ToObject(t, Type.GetTypeCode(t) == TypeCode.Int64 || Type.GetTypeCode(t) == TypeCode.UInt64 ? *(long*)p : *(int*)p);
            switch (Type.GetTypeCode(t))
            {
                case TypeCode.Boolean: return *(int*)p != 0;
                case TypeCode.Char: return (char)*(int*)p;
                case TypeCode.Int32: return *(int*)p;
                case TypeCode.Int64: return *(long*)p;
                case TypeCode.Single: return *(float*)p;
                case TypeCode.Double: return *(double*)p;
            }
            return Marshal.PtrToStructure((IntPtr)p, t);
        }

        static void Write(Type t, object? v, byte* s, object?[] refs, int op)
        {
            if (!t.IsValueType) { refs[op] = v; return; }
            byte* p = s + op;
            if (t.IsEnum)
            {
                if (Type.GetTypeCode(t) == TypeCode.Int64 || Type.GetTypeCode(t) == TypeCode.UInt64) *(long*)p = Convert.ToInt64(v);
                else *(int*)p = Convert.ToInt32(v);
                return;
            }
            switch (Type.GetTypeCode(t))
            {
                case TypeCode.Boolean: *(int*)p = (bool)v! ? 1 : 0; return;
                case TypeCode.Char: *(int*)p = (char)v!; return;
                case TypeCode.Int32: *(int*)p = (int)v!; return;
                case TypeCode.Int64: *(long*)p = (long)v!; return;
                case TypeCode.Single: *(float*)p = (float)v!; return;
                case TypeCode.Double: *(double*)p = (double)v!; return;
            }
            Marshal.StructureToPtr(v!, (IntPtr)p, false);
        }
    }
}
