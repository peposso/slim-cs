#if !SLIMCS // the runtime: not read by SlimCs itself (a script compiler uses the host's)
using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.InteropServices;

namespace SlimCs
{
    /// <summary>
    /// Box contents without a class-initialization check: a static method of SlimBindings (a class with static fields) gets
    /// one at every call site on IL2CPP (19 in Vm.Exec, docs/PERF_NOTES.md). This class has no static fields.
    /// </summary>
    internal static class Boxes
    {
        sealed class RawBox { public byte First; }

        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
        internal static ref byte Payload(object box) => ref System.Runtime.CompilerServices.Unsafe.As<RawBox>(box).First;
    }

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
        /// <summary>foreach over a collection whose GetEnumerator() returns a struct: that enumerator in place (true) or IEnumerator&lt;T&gt;.</summary>
        public static bool UseStructEnumerators = true;
        /// <summary>Diagnostics: the adapter type the last compiled foreach over a collection chose.</summary>
        public static string? LastEnumAdapter;

        /// <summary>
        /// A call of a delegate value that is a lambda of the running script executes the lambda's code directly in the VM
        /// (default). Off: every delegate call goes through Delegate.Invoke (for comparison / debugging).
        /// </summary>
        public static bool UseDirectLambdaCalls = true;

        /// <summary>
        /// IL2CPP players only: call members without a generated wrapper through their native method pointer
        /// (MethodInfo::methodPointer). Set it from Unity under <c>#if ENABLE_IL2CPP &amp;&amp; !UNITY_EDITOR</c>.
        /// Default: on when running on IL2CPP (<see cref="IsIl2Cpp"/>). Never enable on CoreCLR/Mono (the pointer is not a C function there).
        /// </summary>
        public static bool UseIl2CppMethodPointers = DetectIl2Cpp() && MethodPointerAtHead(); // not IsIl2Cpp: declared below (textual init order)

        /// <summary>
        /// The fast path reads MethodInfo::methodPointer as the first word of the MethodInfo (an IL2CPP internal). Checked
        /// without calling anything: a delegate to a static method holds the same code address in its method_ptr (set by
        /// the generated constructor, read here by reflection). A later IL2CPP with another layout gives false: the slow
        /// path, not a call to a wrong address.
        /// </summary>
        static bool MethodPointerAtHead()
        {
            try
            {
                var field = typeof(Delegate).GetField("method_ptr", BindingFlags.NonPublic | BindingFlags.Instance);
                if (field == null) return false;
                Func<int, int> d = Il2CppProbe;
                var viaDelegate = (IntPtr)field.GetValue(d)!;
                var m = typeof(SlimBindings).GetMethod(nameof(Il2CppProbe), BindingFlags.NonPublic | BindingFlags.Static)!;
                return viaDelegate != IntPtr.Zero && viaDelegate == *(IntPtr*)m.MethodHandle.Value;
            }
            catch (Exception) { return false; }
        }

        /// <summary>
        /// Running on IL2CPP: there a managed function pointer (ldftn) is the method's MethodInfo*, the same value as its
        /// MethodHandle; CoreCLR / Mono give a code address instead (no call made, so the check is safe everywhere).
        /// </summary>
        public static readonly bool IsIl2Cpp = DetectIl2Cpp();

        static int Il2CppProbe(int x) => x + 1;

        static bool DetectIl2Cpp()
        {
            try
            {
                delegate*<int, int> f = &Il2CppProbe;
                var m = typeof(SlimBindings).GetMethod(nameof(Il2CppProbe), BindingFlags.NonPublic | BindingFlags.Static)!;
                return (IntPtr)f == m.MethodHandle.Value;
            }
            catch (Exception) { return false; }
        }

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

        // Sizes and field offsets are the managed ones (Unsafe.SizeOf / probing a boxed instance): Marshal.SizeOf / OffsetOf
        // describe the marshalled layout (bool is 4 bytes) and reject auto-layout and generic structs (DateTime, Nullable<T>).
        static readonly Dictionary<Type, int> Sizes = new Dictionary<Type, int>();
        static readonly Dictionary<FieldInfo, int> Offsets = new Dictionary<FieldInfo, int>();
        static readonly MethodInfo SizeOfDefinition = typeof(SlimBindings).GetMethod(nameof(SizeOfT), BindingFlags.NonPublic | BindingFlags.Static)!;
        static int SizeOfT<T>() => System.Runtime.CompilerServices.Unsafe.SizeOf<T>();

        // sizes known without MakeGenericMethod (NativeAOT has no code for SizeOfT<T> of a type nothing instantiated):
        // primitives, and structs with an explicit packed size (the BitsN of script structs)
        static int? KnownSize(Type t)
        {
            if (t.IsPrimitive) return t == typeof(bool) || t == typeof(byte) || t == typeof(sbyte) ? 1 : t == typeof(char) || t == typeof(short) || t == typeof(ushort) ? 2
                : t == typeof(int) || t == typeof(uint) || t == typeof(float) ? 4 : t == typeof(long) || t == typeof(ulong) || t == typeof(double) ? 8 : IntPtr.Size;
            if (t.IsEnum) return KnownSize(Enum.GetUnderlyingType(t));
            if (t.StructLayoutAttribute is { Pack: 1, Size: > 0 } sl && t.Assembly == typeof(SlimBindings).Assembly) return sl.Size;
            return null;
        }

        /// <summary>The first byte of a boxed value (just after the object header). Hot code calls <see cref="Boxes.Payload"/>.</summary>
        internal static ref byte Payload(object box) => ref Boxes.Payload(box);

        internal static int SizeOf(Type t)
        {
            if (t is TypeDelegator) t = t.UnderlyingSystemType; // a value-held script struct: its BitsN
            if (Layouts.TryGetValue(t, out var l)) return l.Size;
            lock (Sizes)
            {
                if (!Sizes.TryGetValue(t, out int n)) Sizes[t] = n = KnownSize(t) ?? (int)SizeOfDefinition.MakeGenericMethod(t).Invoke(null, null)!;
                return n;
            }
        }

        /// <summary>
        /// Unity's UnsafeUtility.GetFieldOffset(FieldInfo) through reflection (exact on every Unity version / runtime); null
        /// outside Unity. For a class field it counts the object header: HeaderBytes (measured on a one-field class) is taken off.
        /// </summary>
        static readonly Func<FieldInfo, int>? UnityOffset = FindUnityOffset();
        sealed class OneField { public long A = 0; }
        static readonly int HeaderBytes = UnityOffset == null ? 0 : UnityOffset(typeof(OneField).GetField(nameof(OneField.A))!);

        static Func<FieldInfo, int>? FindUnityOffset()
        {
            try
            {
                var u = Type.GetType("Unity.Collections.LowLevel.Unsafe.UnsafeUtility, UnityEngine.CoreModule");
                var m = u?.GetMethod("GetFieldOffset", BindingFlags.Public | BindingFlags.Static, null, new[] { typeof(FieldInfo) }, null);
                if (m == null || m.ReturnType != typeof(int)) return null;
                var d = (Func<FieldInfo, int>)m.CreateDelegate(typeof(Func<FieldInfo, int>));
                d(typeof(OneField).GetField(nameof(OneField.A))!); // the CoreModule loaded outside Unity: its native calls throw
                return d;
            }
            catch (Exception) { return null; }
        }

        /// <summary>Unity's offset of f from the first byte of its struct / the first field of its object, or -1.</summary>
        internal static int UnityFieldOffset(FieldInfo f)
        {
            if (UnityOffset == null || f.IsStatic) return -1;
            try { int o = UnityOffset(f); if (!f.DeclaringType!.IsValueType) o -= HeaderBytes; return o >= 0 ? o : -1; }
            catch (Exception) { return -1; }
        }

        internal static int OffsetOf(Type t, FieldInfo f)
        {
            if (Layouts.TryGetValue(t, out var l) && l.Offsets.TryGetValue(f.Name, out var o)) return o;
            lock (Offsets)
            {
                if (!Offsets.TryGetValue(f, out int at))
                {
                    at = UnityFieldOffset(f);
                    if (at < 0) at = ProbeOffset(t, f);
                    if (at < 0) at = (int)Marshal.OffsetOf(t, f.Name);
                    Offsets[f] = at;
                }
                return at;
            }
        }

        /// <summary>
        /// Offset of field f inside struct t: store a value whose bytes are all 1 into the field of a zeroed box and
        /// find the first non-zero byte. -1 when the field cannot be probed.
        /// </summary>
        static int ProbeOffset(Type t, FieldInfo f)
        {
            try
            {
                int size = SizeOf(f.FieldType), total = SizeOf(t);
                object sentinel = Activator.CreateInstance(f.FieldType)!;
                ref byte s = ref Payload(sentinel);
                for (int i = 0; i < size; i++) System.Runtime.CompilerServices.Unsafe.Add(ref s, i) = 1;
                object box = Activator.CreateInstance(t)!;
                f.SetValue(box, sentinel);
                ref byte head = ref Payload(box);
                for (int at = 0; at + size <= total; at++)
                {
                    if (System.Runtime.CompilerServices.Unsafe.Add(ref head, at) == 0) continue;
                    for (int i = 0; i < size; i++) if (System.Runtime.CompilerServices.Unsafe.Add(ref head, at + i) != 1) return -1;
                    return at;
                }
            }
            catch (Exception) { }
            return -1;
        }

        /// <summary>
        /// Read and write the fields of objects in place (no reflection, no boxes). False: FieldInfo.GetValue / SetValue.
        /// Set before the first script is parsed.
        /// </summary>
        public static bool UseFieldOffsets = true;

        /// <summary>
        /// The address of a static field's storage, or IntPtr.Zero (then reflection / a generated wrapper is used). A script
        /// reads and writes it in place (Op.LdSt* / StSt*; a reference store goes through `ref object`, where IL2CPP puts its write barrier). Default: on IL2CPP, from the
        /// IL2CPP field / class data (<see cref="Il2CppStaticAddress"/>); null elsewhere. Set your own only for storage that
        /// never moves. Set before the first script is parsed.
        /// </summary>
        public static Func<FieldInfo, IntPtr>? StaticFieldAddress = DetectIl2Cpp() ? Il2CppStaticAddress : null;

        // Il2CppClass: the byte offset of static_fields, found once (-1: not found, the fast path stays off)
        static int _staticFieldsAt = -2;
        static long _staticProbe = 0x5A17_C5A1_7E57_0001;

        /// <summary>
        /// IL2CPP: FieldHandle.Value is the field's FieldInfo { name, type, parent (Il2CppClass*), offset }; a static field
        /// is at parent->static_fields + offset. Where static_fields lies in Il2CppClass differs between versions: found
        /// once by looking in the class of _staticProbe for the word that equals its storage address minus its offset
        /// (words compared, nothing dereferenced). Thread-static / special-static fields (offset &lt; 0) and generic
        /// classes are left out.
        /// </summary>
        internal static IntPtr Il2CppStaticAddress(FieldInfo f)
        {
            try
            {
                if (!f.IsStatic || f.IsLiteral || f.DeclaringType == null || f.DeclaringType.IsGenericType) return IntPtr.Zero;
                if (_staticFieldsAt == -2) _staticFieldsAt = FindStaticFieldsAt();
                if (_staticFieldsAt < 0) return IntPtr.Zero;
                byte* fi = (byte*)f.FieldHandle.Value;
                if (fi == null || !NameIs(*(byte**)fi, f.Name)) return IntPtr.Zero;
                int off = *(int*)(fi + 3 * IntPtr.Size);
                if (off < 0) return IntPtr.Zero;
                System.Runtime.CompilerServices.RuntimeHelpers.RunClassConstructor(f.DeclaringType.TypeHandle); // static_fields is allocated by then
                byte* klass = *(byte**)(fi + 2 * IntPtr.Size);
                byte* statics = *(byte**)(klass + _staticFieldsAt);
                return statics == null ? IntPtr.Zero : (IntPtr)(statics + off);
            }
            catch (Exception) { return IntPtr.Zero; }
        }

        static bool NameIs(byte* p, string name)
        {
            if (p == null) return false;
            for (int i = 0; i < name.Length; i++) if (p[i] != name[i]) return false;
            return p[name.Length] == 0;
        }

        static int FindStaticFieldsAt()
        {
            var f = typeof(SlimBindings).GetField(nameof(_staticProbe), BindingFlags.NonPublic | BindingFlags.Static)!;
            byte* fi = (byte*)f.FieldHandle.Value;
            if (fi == null || !NameIs(*(byte**)fi, f.Name)) return -1;
            int off = *(int*)(fi + 3 * IntPtr.Size);
            if (off < 0) return -1;
            fixed (long* at = &_staticProbe)
            {
                byte* want = (byte*)at - off;
                byte* klass = *(byte**)(fi + 2 * IntPtr.Size);
                for (int i = 0; i < 64; i++) if (((byte**)klass)[i] == want) return i * IntPtr.Size;
            }
            return -1;
        }

        static readonly Dictionary<FieldInfo, int> ClassOffsets = new Dictionary<FieldInfo, int>();

        /// <summary>
        /// Offset of an instance field of a class from the object's first field, or -1 when it cannot be found (then reflection is used).
        /// Found once per field: a value with no zero byte (or a reference) is stored through reflection into the field of a zeroed
        /// instance, and the first non-zero bytes of the instance are where the field is. `concrete` is a type to instantiate when
        /// the declaring type is abstract.
        /// </summary>
        internal static int ClassFieldOffset(Type concrete, FieldInfo f)
        {
            var seen = _classOffsetsSeen ??= new Dictionary<FieldInfo, int>(); // (per thread, in front of the lock)
            if (seen.TryGetValue(f, out int r)) return r;
            return seen[f] = ClassFieldOffsetLocked(concrete, f);
        }

        [ThreadStatic] static Dictionary<FieldInfo, int>? _classOffsetsSeen;

        static int ClassFieldOffsetLocked(Type concrete, FieldInfo f)
        {
            lock (ClassOffsets)
            {
                if (!ClassOffsets.TryGetValue(f, out int at))
                {
                    at = UnityFieldOffset(f);
                    if (at < 0) at = ProbeClassField(concrete, f);
                    ClassOffsets[f] = at;
                }
                return at;
            }
        }

        static int ProbeClassField(Type concrete, FieldInfo f)
        {
            const int Limit = 1 << 16;
            try
            {
                var t = f.DeclaringType!.IsAbstract ? concrete : f.DeclaringType;
                if (t.IsAbstract || t.IsInterface || t.IsValueType || t.ContainsGenericParameters || t == typeof(string) || t.IsArray || typeof(Delegate).IsAssignableFrom(t)) return -1;
                var ft = f.FieldType;
                object o = System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(t); // zeroed, no constructor
                GC.SuppressFinalize(o);
                ref byte head = ref Payload(o);
                if (!ft.IsValueType)
                {
                    object v;
                    if (ft.IsAssignableFrom(typeof(string))) v = "x";
                    else if (ft.IsAbstract || ft.IsInterface || ft.IsArray || ft.ContainsGenericParameters || typeof(Delegate).IsAssignableFrom(ft)) return -1;
                    else { v = System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(ft); GC.SuppressFinalize(v); }
                    f.SetValue(o, v);
                    for (int i = 0; i < Limit; i += IntPtr.Size)
                    {
                        ref byte p = ref System.Runtime.CompilerServices.Unsafe.Add(ref head, i);
                        if (System.Runtime.CompilerServices.Unsafe.As<byte, IntPtr>(ref p) == IntPtr.Zero) continue;
                        return ReferenceEquals(System.Runtime.CompilerServices.Unsafe.As<byte, object>(ref p), v) ? i : -1;
                    }
                    return -1;
                }
                int size = SizeOf(ft);
                object sentinel = Activator.CreateInstance(ft)!;
                ref byte sb = ref Payload(sentinel);
                for (int i = 0; i < size; i++) System.Runtime.CompilerServices.Unsafe.Add(ref sb, i) = 1;
                f.SetValue(o, sentinel);
                for (int i = 0; i < Limit; i++)
                {
                    if (System.Runtime.CompilerServices.Unsafe.Add(ref head, i) == 0) continue;
                    for (int k = 0; k < size; k++) if (System.Runtime.CompilerServices.Unsafe.Add(ref head, i + k) != 1) return -1;
                    return i;
                }
            }
            catch (Exception) { }
            return -1;
        }

        /// <summary>A box of the struct at p.</summary>
        internal static object Box(Type t, byte* p)
        {
            object box = Activator.CreateInstance(t)!;
            System.Runtime.CompilerServices.Unsafe.CopyBlockUnaligned(ref Payload(box), ref *p, (uint)SizeOf(t));
            return box;
        }

        /// <summary>Copies the struct inside a box to p.</summary>
        internal static void Unbox(Type t, object box, byte* p) =>
            System.Runtime.CompilerServices.Unsafe.CopyBlockUnaligned(ref *p, ref Payload(box), (uint)SizeOf(t));
    }

    internal sealed class MemberComparer : IEqualityComparer<MemberInfo>
    {
        public static readonly MemberComparer Instance = new MemberComparer();
        // NativeAOT has no metadata tokens (MetadataToken throws): there MemberInfo.Equals compares the members themselves
        static readonly bool Tokens = HasTokens();
        static bool HasTokens() { try { return typeof(MemberComparer).GetField(nameof(Instance))!.MetadataToken != 0; } catch (Exception) { return false; } }

        public bool Equals(MemberInfo? a, MemberInfo? b) =>
            ReferenceEquals(a, b) || (a != null && b != null && (Tokens ? a.MetadataToken == b.MetadataToken && a.Module == b.Module : a.Name == b.Name && a.Equals(b))
                && a.DeclaringType == b.DeclaringType && SameMethodArgs(a, b));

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
        public int GetHashCode(MemberInfo m) => Tokens ? m.MetadataToken : m.Name.GetHashCode();
    }

    internal sealed class FieldKeyComparer : IEqualityComparer<(FieldInfo, bool)>
    {
        public static readonly FieldKeyComparer Instance = new FieldKeyComparer();
        public bool Equals((FieldInfo, bool) a, (FieldInfo, bool) b) => a.Item2 == b.Item2 && MemberComparer.Instance.Equals(a.Item1, b.Item1);
        public int GetHashCode((FieldInfo, bool) k) => MemberComparer.Instance.GetHashCode(k.Item1) * 2 + (k.Item2 ? 1 : 0);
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

        internal static object? Read(Type t, byte* s, object?[] refs, int op)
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
                case TypeCode.Byte: return (byte)*(int*)p;
                case TypeCode.SByte: return (sbyte)*(int*)p;
                case TypeCode.Int16: return (short)*(int*)p;
                case TypeCode.UInt16: return (ushort)*(int*)p;
                case TypeCode.UInt32: return *(uint*)p;
                case TypeCode.UInt64: return *(ulong*)p;
            }
            if (Compiler.IsBoxed(t)) return refs[op]; // already a box (or null for a Nullable<T>)
            return SlimBindings.Box(t, p);
        }

        internal static void Write(Type t, object? v, byte* s, object?[] refs, int op)
        {
            if (!t.IsValueType) { refs[op] = v; return; }
            byte* p = s + op;
            if (t.IsEnum)
            {
                var code = Type.GetTypeCode(t);
                if (code == TypeCode.UInt64) *(long*)p = unchecked((long)Convert.ToUInt64(v));
                else if (code == TypeCode.Int64) *(long*)p = Convert.ToInt64(v);
                else *(int*)p = unchecked((int)Convert.ToInt64(v));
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
                case TypeCode.Byte: *(int*)p = (byte)v!; return;
                case TypeCode.SByte: *(int*)p = (sbyte)v!; return;
                case TypeCode.Int16: *(int*)p = (short)v!; return;
                case TypeCode.UInt16: *(int*)p = (ushort)v!; return;
                case TypeCode.UInt32: *(uint*)p = (uint)v!; return;
                case TypeCode.UInt64: *(ulong*)p = (ulong)v!; return;
            }
            if (Compiler.IsBoxed(t)) { refs[op] = v; return; }
            SlimBindings.Unbox(t, v!, p);
        }
    }
}
#endif
