using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;

namespace SlimCs
{
    /// <summary>C# interop: type/member resolution, struct places, calls (generated wrapper or reflection).</summary>
    internal sealed partial class Compiler
    {
        sealed class TypeMarker { }
        sealed class NamespaceMarker { }
        sealed class MethodGroupMarker { }
        sealed class VoidMarker { }

        static readonly Type TTypeRef = typeof(TypeMarker), TNamespace = typeof(NamespaceMarker),
            TMethodGroup = typeof(MethodGroupMarker), TVoid = typeof(void);

        const BindingFlags PublicAll = BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static;

        readonly List<string> _usings = new List<string>(SlimScript.DefaultNamespaces); // (an engine replaces them with its Namespaces)
        readonly Dictionary<string, ScriptClassType> _classes = new Dictionary<string, ScriptClassType>(); // script classes by name
        internal readonly List<ScriptType> _classList = new List<ScriptType>();
        readonly HashSet<string> _ownUsings = new HashSet<string>(); // written in the script, or of a parameter / result type

        // ---------------- type model ----------------

        static readonly Dictionary<Type, bool> UnmanagedCache = new Dictionary<Type, bool>();

        static bool IsUnmanagedStruct(Type t)
        {
            if (!t.IsValueType || t.IsPrimitive || t.IsEnum || t.IsPointer || PtrInvokers.RefLike(t)) return false;
            lock (UnmanagedCache)
            {
                if (UnmanagedCache.TryGetValue(t, out var r)) return r;
                r = t.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
                    .All(f => f.FieldType.IsPrimitive || f.FieldType.IsEnum || f.FieldType.IsPointer || IsUnmanagedStruct(f.FieldType));
                UnmanagedCache[t] = r;
                return r;
            }
        }

        static bool IsStruct(Type t) => KindOf(t) == Kind.Struct;

        /// <summary>Values stored as 4 bytes (bool/char are widened to int in slots).</summary>
        static bool Is32(Type t) => KindOf(t) == Kind.I32 || KindOf(t) == Kind.F32;

        /// <summary>Struct fields narrower than an int slot: accessed through LdU8/StU8/LdU16/StU16.</summary>
        static bool IsNarrowField(Member m) => m.Kind == MemberKind.StructField && NarrowBytes(m.Field!.FieldType) > 0;

        /// <summary>Storage width of a type narrower than its int slot (1: bool / byte / sbyte, 2: char / short / ushort), else 0.</summary>
        static int NarrowBytes(Type t)
        {
            t = Under(t);
            return t == TBool || t == TByte || t == TSByte ? 1 : t == TChar || t == TShort || t == TUShort ? 2 : 0;
        }

        /// <summary>Bytes a value of t occupies in the value area (multiple of 8).</summary>
        static int SlotBytes(Type t) => RefLike(t) ? 24 : IsStruct(t) ? (SlimBindings.SizeOf(t) + 7) & ~7 : 8; // (a span argument: SpanArgExpr)

        static bool IsMarker(Type t) => t == TTypeRef || t == TNamespace || t == TMethodGroup;

        // ---------------- name resolution ----------------

        static readonly Dictionary<string, Type?> TypeCache = new Dictionary<string, Type?>();
        // Assembly loads bump _asmVersion: the caches check a number instead of calling AppDomain.GetAssemblies (a new array
        // of every assembly on each call: 4.4 MB over one Stb compile in the Editor, docs/PERF_NOTES.md)
        static int _asmVersion = 1, _typeCacheVersion;
        static readonly HashSet<string> _namespaces = new HashSet<string>();
        static readonly HashSet<System.Reflection.Assembly> _nsScanned = new HashSet<System.Reflection.Assembly>();
        static int _nsVersion;
        static Compiler() => AppDomain.CurrentDomain.AssemblyLoad += (_, __) => System.Threading.Interlocked.Increment(ref _asmVersion);

        // per thread, in front of the lock: a found type stays (ShowInternalTypes only adds), a miss holds until an assembly
        // loads (or ClearTypeCache)
        [ThreadStatic] static Dictionary<string, (Type? T, int Ver)>? _typeHits;

        static Type? FindType(string fullName)
        {
            var hits = _typeHits ??= new Dictionary<string, (Type?, int)>();
            if (hits.TryGetValue(fullName, out var h) && (h.T != null || h.Ver == _asmVersion)) return h.T;
            int ver = _asmVersion;
            var r = FindTypeLocked(fullName);
            hits[fullName] = (r, ver);
            return r;
        }

        static Type? FindTypeLocked(string fullName)
        {
            lock (TypeCache)
            {
                if (TypeCache.TryGetValue(fullName, out var t) && (t != null || _asmVersion == _typeCacheVersion)) return t;
                _typeCacheVersion = _asmVersion; // a miss is retried once more assemblies are loaded
                t = Type.GetType(fullName);
                if (t == null)
                    foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
                    {
                        if (asm.IsDynamic) continue;
                        t = asm.GetType(fullName);
                        if (t != null) break;
                    }
                if (t != null && (!t.IsPublic && !t.IsNestedPublic) && !InternalAsms.Contains(t.Assembly)) t = null;
                TypeCache[fullName] = t;
                return t;
            }
        }

        internal static readonly HashSet<System.Reflection.Assembly> InternalAsms = new HashSet<System.Reflection.Assembly>(); // SlimScript.ShowInternalTypes
        internal static void ClearTypeCache() { lock (TypeCache) { TypeCache.Clear(); System.Threading.Interlocked.Increment(ref _asmVersion); } }

        static bool IsNamespace(string ns)
        {
            lock (TypeCache)
            {
                if (_namespaces.Contains(ns)) return true;
                if (_nsVersion == _asmVersion) return false;
                _nsVersion = _asmVersion;
                // only the assemblies not scanned yet (the Editor loads one per script eval)
                foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
                {
                    if (asm.IsDynamic || !_nsScanned.Add(asm)) continue;
                    Type[] types;
                    try { types = asm.GetExportedTypes(); } catch { continue; }
                    foreach (var t in types)
                        for (var n = t.Namespace; !string.IsNullOrEmpty(n); n = n!.Contains('.') ? n.Substring(0, n.LastIndexOf('.')) : null)
                            if (!_namespaces.Add(n!)) break; // its parents are in already
                }
                return _namespaces.Contains(ns);
            }
        }

        readonly HashSet<string> _enumNames = new HashSet<string>();
        // script enums: value -> member name (the first member of a value, as C# prints it)
        readonly Dictionary<string, Dictionary<int, string>> _enumTables = new Dictionary<string, Dictionary<int, string>>();

        static Dictionary<int, string> EnumTable(Dictionary<string, int> values)
        {
            var r = new Dictionary<int, string>();
            foreach (var kv in values) if (!r.ContainsKey(kv.Value)) r[kv.Value] = kv.Key;
            return r;
        }

        /// <summary>The enum of a declared type name (a bare script enum), else null. Collections of an enum carry it in
        /// their type (ScriptEnumType as a type argument / array element: ResolveTypeArg).</summary>
        string? EnumTag(string? typeName) => typeName != null && _enumTables.ContainsKey(typeName.Trim()) ? typeName.Trim() : null;

        /// <summary>The script enum of a bound int expression (a literal / cast, a variable, field, function or element of one), else null.</summary>
        static string? EnumOf(Expr e) => e switch
        {
            NameExpr { Via: { } via } => EnumOf(via),
            NameExpr n => n.Local?.Enum,
            MemberExpr { M: { Kind: MemberKind.ScriptField } m } => m.SField!.Enum,
            CallExpr { Callee: NameExpr { Local: { Func: not null } fl } } => fl.Enum, // a script function returning an enum
            CondExpr c => EnumOf(c.Then) is string te && (EnumOf(c.Else) == te || c.Else is LitExpr { Value: int }) ? te : EnumOf(c.Else) is string ee && c.Then is LitExpr { Value: int } ? ee : null,
            _ => EnumOfNode(e), // (literals, casts, and values read from a type holding the enum: Bind)
        };

        /// <summary>The script enum an int expression is of (an int of that enum: ToString / string / object give its name).</summary>
        // (per thread: the compile running; emptied when the outermost compile ends, Compile3)
        [ThreadStatic] static Dictionary<Expr, string>? ExprEnums;
        static string? EnumOfNode(Expr e) => e is LitExpr l ? l.Enum : e is CastExpr c ? c.Enum : ExprEnums != null && ExprEnums.Count > 0 && ExprEnums.TryGetValue(e, out var n) ? n : null;
        static void SetEnum(Expr e, string name)
        {
            if (e is LitExpr l) l.Enum = name;
            else if (e is CastExpr c) c.Enum = name;
            else (ExprEnums ??= new Dictionary<Expr, string>())[e] = name;
        }

        /// <summary>The name of the int value of e (a script enum's, Expr.Enum) into dst: ScriptEnums.Name.</summary>
        void EmitEnumName(Expr e, int dst)
        {
            int v = AnyAs(e, TInt);
            int tbl = Temp(typeof(Dictionary<int, string>));
            EmitConst(tbl, _enumTables[EnumOf(e)!], typeof(Dictionary<int, string>));
            EmitCallRaw(typeof(ScriptEnums).GetMethod(nameof(ScriptEnums.Name))!, null, new[] { tbl, v }, dst);
        }
        readonly Dictionary<string, string> _typeAliases = new Dictionary<string, string>();

        /// <summary>
        /// The type of a host member read on owner (List&lt;Enemy&gt;: a ScriptGenericType) when the member is declared with the
        /// type's parameter T (or T[], IEnumerable&lt;T&gt;, ...): the script's type again (Enemy, not ScriptObject). A generic
        /// method's own parameter (Enumerable.First&lt;TSource&gt;) is mapped when its value is one of owner's erased arguments.
        /// </summary>
        /// <summary>t with the tuple element names a host member declares ([TupleElementNames]: List&lt;(string Type, int Pos)&gt;), so .Type reads Item1.</summary>
        [ThreadStatic] static Dictionary<MemberInfo, IList<CustomAttributeTypedArgument>?>? _tupleNameCache; // (per thread: no lock)

        static Type TupleNames(Type t, MemberInfo? m)
        {
            if (m == null || t is ScriptGenericType || !t.IsGenericType && !t.IsArray) return t;
            IList<CustomAttributeTypedArgument>? names;
            var cache = _tupleNameCache ??= new Dictionary<MemberInfo, IList<CustomAttributeTypedArgument>?>();
            if (!cache.TryGetValue(m, out names))
            {
                try
                {
                    var attrs = m is MethodInfo mi ? mi.ReturnParameter.GetCustomAttributesData() : m.GetCustomAttributesData();
                    foreach (var a in attrs)
                        if (a.AttributeType.FullName == "System.Runtime.CompilerServices.TupleElementNamesAttribute" && a.ConstructorArguments.Count == 1 && a.ConstructorArguments[0].Value is IList<CustomAttributeTypedArgument> l) names = l;
                }
                catch (Exception) { }
                cache[m] = names;
            }
            if (names == null) return t;
            int at = 0;
            return Named(t);
            Type Named(Type x)
            {
                if (x.IsArray) { var e = Named(x.GetElementType()!); return ReferenceEquals(e, x.GetElementType()) ? x : x.GetArrayRank() == 1 ? e.MakeArrayType() : e.MakeArrayType(x.GetArrayRank()); }
                if (!x.IsGenericType) return x;
                var args = x.GetGenericArguments();
                string?[]? own = null;
                if (ScriptTypes.IsTuple(x))
                {
                    own = new string?[args.Length];
                    for (int i = 0; i < args.Length && at < names.Count; i++) own[i] = names[at++].Value as string;
                    if (Array.TrueForAll(own, n => n == null)) own = null;
                }
                var na = new Type[args.Length];
                bool changed = own != null;
                for (int i = 0; i < args.Length; i++) { na[i] = Named(args[i]); changed |= !ReferenceEquals(na[i], args[i]); }
                return changed ? ScriptGenericType.Of(x, na, own) : x;
            }
        }

        static Type Unerase(Type actual, Type? owner, MethodInfo? m, int param = -1, Dictionary<Type, Type>? byArgs = null)
        {
            if (m == null) return actual;
            Type[] sargs = Type.EmptyTypes, ownerArgs = Type.EmptyTypes;
            if (owner is ScriptGenericType sg) { sargs = sg.Args; ownerArgs = sg.UnderlyingSystemType.GetGenericArguments(); }
            else if (owner is ScriptArrayType sa && m.IsGenericMethod) { sargs = new[] { sa.GetElementType() }; ownerArgs = new[] { ScriptTypes.Erase(sa.GetElementType()) }; } // Enemy[] as IEnumerable<Enemy> (arr.OrderBy(e => e.Hp))
            else if (byArgs == null) return actual;
            Type open;
            try
            {
                var om = m.IsGenericMethod ? m.GetGenericMethodDefinition() : m;
                if (om.DeclaringType is { IsConstructedGenericType: true } dt)
                    om = (MethodInfo)MethodBase.GetMethodFromHandle(om.MethodHandle, dt.GetGenericTypeDefinition().TypeHandle)!; // (List<T>.ConvertAll<TOutput>: T and TOutput open)
                open = param < 0 ? om.ReturnType : Params(om)[param].ParameterType;
                if (open.IsByRef) open = open.GetElementType()!; // (out TValue: the parameter's element type)
            }
            catch (Exception) { return actual; }
            var margs = m.IsGenericMethod ? m.GetGenericArguments() : Type.EmptyTypes;
            // an array receiver: only the method's parameter its elements bind (TSource of IEnumerable<TSource>; TKey erases alike)
            Type? srcParam = null;
            if (owner is ScriptArrayType)
            {
                var p0 = Params(m.GetGenericMethodDefinition())[0].ParameterType;
                srcParam = p0.IsArray ? p0.GetElementType() : p0.IsGenericType ? p0.GetGenericArguments()[0] : null;
                if (srcParam == null || !srcParam.IsGenericParameter) return actual;
            }
            Type Map(Type o, Type a)
            {
                if (o.IsGenericParameter)
                {
                    if (o.DeclaringMethod == null) return owner is ScriptGenericType && o.GenericParameterPosition < sargs.Length && ScriptTypes.Erase(sargs[o.GenericParameterPosition]) == a ? sargs[o.GenericParameterPosition] : a;
                    if (byArgs != null && byArgs.TryGetValue(o, out var st) && ScriptTypes.Erase(st) == a) return st; // T from a script-typed argument (Task.FromResult(enemy))
                    var v = margs[o.GenericParameterPosition];
                    if (srcParam != null && o != srcParam) return a;
                    for (int j = 0; j < ownerArgs.Length; j++) if (ownerArgs[j] == v && j < sargs.Length) return sargs[j];
                    return a;
                }
                if (o.IsArray && a.IsArray) { var e = Map(o.GetElementType()!, a.GetElementType()!); return ReferenceEquals(e, a.GetElementType()) ? a : e.MakeArrayType(); }
                if (o.IsGenericType && a.IsConstructedGenericType && o.ContainsGenericParameters)
                {
                    var oa = o.GetGenericArguments(); var aa = a.GetGenericArguments();
                    var mapped = new Type[aa.Length];
                    for (int i = 0; i < aa.Length; i++) mapped[i] = i < oa.Length ? Map(oa[i], aa[i]) : aa[i];
                    return ScriptGenericType.Of(a, mapped);
                }
                return a;
            }
            return Map(open, actual);
        }

        /// <summary>
        /// A generic method's parameters (of its definition) bound to script types by the call's arguments: Task.FromResult(e)
        /// with e an Enemy gives T -> Enemy; null when there are none (Unerase's byArgs).
        /// </summary>
        Dictionary<Type, Type>? ScriptMethodArgs(MethodInfo m, List<Expr> args)
        {
            if (!m.IsGenericMethod) return null;
            Dictionary<Type, Type>? map = null;
            ParameterInfo[] ps;
            try { ps = Params(m.GetGenericMethodDefinition()); } catch (Exception) { return null; }
            void Collect(Type o, Type st)
            {
                if (o.IsByRef) o = o.GetElementType()!;
                if (o.IsGenericParameter) { if (o.DeclaringMethod != null && !(map ??= new Dictionary<Type, Type>()).ContainsKey(o)) map[o] = st; return; }
                if (o.IsArray && st is ScriptArrayType sa) { Collect(o.GetElementType()!, sa.GetElementType()!); return; }
                if (o.IsGenericType && o.ContainsGenericParameters && st is ScriptGenericType sg)
                {
                    var oa = o.GetGenericArguments();
                    // the same definition: argument by argument; an interface it implements with one argument (IEnumerable<T>
                    // of List<Enemy>): that argument (a wrong guess is dropped by Unerase: its erasure must match)
                    if (sg.UnderlyingSystemType.GetGenericTypeDefinition() == o.GetGenericTypeDefinition()) { for (int k = 0; k < oa.Length && k < sg.Args.Length; k++) Collect(oa[k], sg.Args[k]); }
                    else if (AsScriptBase(sg, o.GetGenericTypeDefinition()) is ScriptGenericType sb) Collect(o, sb); // Dictionary<string, E> as IEnumerable<KeyValuePair<string, E>>
                    else if (oa.Length == 1 && sg.Args.Length == 1) Collect(oa[0], sg.Args[0]);
                }
            }
            for (int i = 0; i < ps.Length && i < args.Count; i++)
            {
                var a = args[i] is RefArgExpr ra ? ra.Operand : args[i];
                if (a is LambdaExpr lam)
                {
                    // a lambda whose body gave a script type (InferTypeArgs): its delegate's return type (Task.Run(() => enemy))
                    var pt = ps[i].ParameterType;
                    if (_lamScriptRets != null && _lamScriptRets.TryGetValue(lam, out var lr) && pt.IsGenericType && InvokeOf(pt.GetGenericTypeDefinition()) is MethodInfo inv)
                    {
                        var defArgs = pt.GetGenericTypeDefinition().GetGenericArguments();
                        int at = Array.IndexOf(defArgs, inv.ReturnType);
                        if (at >= 0) Collect(pt.GetGenericArguments()[at], lr);
                    }
                    continue;
                }
                if (a?.Type == TInt && EnumOf(a) is string en && ResolveTypeArg(en) is Type et) { Collect(ps[i].ParameterType, et); continue; } // Tuple.Create(Kind.A): T is Kind
                if (a == null || a.Type == null || !ScriptTypes.IsScript(a.Type)) continue;
                Collect(ps[i].ParameterType, a.Type);
            }
            return map;
        }

        /// <summary>
        /// The base type / interface of sg's runtime type with definition def, its arguments in the script's types:
        /// Dictionary&lt;string, E&gt; and IEnumerable&lt;&gt; give IEnumerable&lt;KeyValuePair&lt;string, E&gt;&gt;. Null when there is none.
        /// </summary>
        static Type? AsScriptBase(ScriptGenericType sg, Type def)
        {
            var real = sg.UnderlyingSystemType;
            if (!real.IsConstructedGenericType) return null;
            var rdef = real.GetGenericTypeDefinition();
            var rparams = rdef.GetGenericArguments();
            Type? openBase = null;
            for (var b = rdef.BaseType; b != null && openBase == null; b = b.BaseType) if (b.IsGenericType && b.GetGenericTypeDefinition() == def) openBase = b;
            if (openBase == null) foreach (var i in rdef.GetInterfaces()) if (i.IsGenericType && i.GetGenericTypeDefinition() == def) { openBase = i; break; }
            if (openBase == null) return null;
            // the open base in terms of rdef's parameters -> the script's arguments (constructions of them: ScriptGenericType)
            Type? Close(Type t)
            {
                if (t.IsGenericParameter) { int k = Array.IndexOf(rparams, t); return k >= 0 && k < sg.Args.Length ? sg.Args[k] : null; }
                if (!t.ContainsGenericParameters) return t;
                if (t.IsArray) return Close(t.GetElementType()!)?.MakeArrayType();
                if (!t.IsGenericType) return null;
                var ta = t.GetGenericArguments();
                var sa = new Type[ta.Length]; var ea = new Type[ta.Length];
                for (int k = 0; k < ta.Length; k++) { if (Close(ta[k]) is not Type c) return null; sa[k] = c; ea[k] = ScriptTypes.Erase(c); }
                Type erased;
                try { erased = t.GetGenericTypeDefinition().MakeGenericType(ea); } catch (ArgumentException) { return null; }
                return ScriptGenericType.Of(erased, sa);
            }
            return Close(openBase);
        }

        /// <summary>A field of a host generic type read on owner (StrongBox&lt;Enemy&gt;.Value): the script's type for its T.</summary>
        static Type UneraseField(FieldInfo f, Type owner)
        {
            if (!(owner is ScriptGenericType sg) || f.DeclaringType != sg.UnderlyingSystemType || !(f.DeclaringType is { IsConstructedGenericType: true } dt)) return f.FieldType;
            if (dt.GetGenericTypeDefinition() == typeof(Ref<>)) return f.FieldType; // (a `ref S` parameter's cell: its field is written in place as the erased type)
            Type open;
            try { open = dt.GetGenericTypeDefinition().GetField(f.Name, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly)!.FieldType; }
            catch (Exception) { return f.FieldType; }
            Type Map(Type o, Type a)
            {
                if (o.IsGenericParameter) return o.DeclaringMethod == null && o.GenericParameterPosition < sg.Args.Length && ScriptTypes.Erase(sg.Args[o.GenericParameterPosition]) == a ? sg.Args[o.GenericParameterPosition] : a;
                if (o.IsArray && a.IsArray) { var e = Map(o.GetElementType()!, a.GetElementType()!); return ReferenceEquals(e, a.GetElementType()) ? a : e.MakeArrayType(); }
                if (o.IsGenericType && a.IsConstructedGenericType && o.ContainsGenericParameters)
                {
                    var oa = o.GetGenericArguments(); var aa = a.GetGenericArguments();
                    var mapped = new Type[aa.Length];
                    for (int i = 0; i < aa.Length; i++) mapped[i] = i < oa.Length ? Map(oa[i], aa[i]) : aa[i];
                    return ScriptGenericType.Of(a, mapped);
                }
                return a;
            }
            return Map(open, f.FieldType);
        }

        /// <summary>ResolveType where a script enum stays itself (a type argument, an array element): ScriptEnumType.</summary>
        Type? ResolveTypeArg(string name)
        {
            name = name.Trim();
            if (_enumNames.Contains(name)) return ScriptEnumType.Of(name);
            return ResolveType(name);
        }

        // ResolveType's results of this compile (found ones: a name not found yet may be declared later). Cleared when the
        // names it reads change (_classes, _usings, _typeAliases, _enumNames: TypeNamesChanged)
        readonly Dictionary<string, Type> _typeMemo = new Dictionary<string, Type>();
        void TypeNamesChanged() => _typeMemo.Clear();

        Type? ResolveType(string name)
        {
            if (_typeMemo.TryGetValue(name, out var m)) return m;
            var r = ResolveTypeCore(name);
            if (r != null) _typeMemo[name] = r;
            return r;
        }

        Type? ResolveTypeCore(string name)
        {
            if (_enumNames.Contains(name)) return typeof(int);
            if (_classes.TryGetValue(name, out var gsc)) return gsc; // a generic script type's copy: "Name<byte>"
            if (_typeAliases.TryGetValue(name, out var alias))
            {
                var at = ResolveType(alias);
                return at != null && _delegateDefaults.ContainsKey(name) ? ScriptGenericType.Of(ScriptTypes.Erase(at), at is ScriptGenericType asg ? asg.Args : at.GetGenericArguments(), null, name) : at; // (its defaults: DelegateDefaults)
            }
            if (name.EndsWith("[]", System.StringComparison.Ordinal)) return ResolveTypeArg(name.Substring(0, name.Length - 2))?.MakeArrayType(); // (Kind[]: remembers Kind)
            if (name.EndsWith("[,]", System.StringComparison.Ordinal)) return ResolveType("SlimCs.Array2<" + name.Substring(0, name.Length - 3) + ">"); // T[,]
            if (name.EndsWith("?", System.StringComparison.Ordinal))
            {
                // T?: Nullable<T> of a value type (a reference type stays itself)
                var inner = ResolveType(name.Substring(0, name.Length - 1));
                if (inner is ScriptGenericType ing && ScriptTypes.IsTuple(ing)) return ScriptGenericType.Of(typeof(Nullable<>).MakeGenericType(ScriptTypes.Erase(ing)), new Type[] { ing }); // (a, b)?: keeps the names
                return inner != null && inner.IsValueType && Nullable.GetUnderlyingType(inner) == null ? Generic(typeof(Nullable<>), ScriptTypes.Erase(inner)) : inner; // (a value struct: Nullable<BitsN>)
            }
            int lt = name.IndexOf('<');
            if (lt > 0 && !name.EndsWith(">", System.StringComparison.Ordinal) && NestedOfGeneric(name) is int cut)
            {
                // Dictionary<K, V>.KeyCollection: the nested type of the construction (closed over the same arguments)
                var outer = ResolveType(name.Substring(0, cut));
                if (outer == null) return null;
                var real = outer.UnderlyingSystemType;
                if (!real.IsGenericType) return null;
                var nested = real.GetGenericTypeDefinition().GetNestedType(name.Substring(cut + 1));
                if (nested == null) return null;
                try { return nested.IsGenericTypeDefinition ? nested.MakeGenericType(real.GetGenericArguments()) : nested; }
                catch (ArgumentException) { return null; }
            }
            if (lt > 0 && name.EndsWith(">", System.StringComparison.Ordinal))
            {
                var args = SplitTypeArgs(name.Substring(lt + 1, name.Length - lt - 2));
                string gn = name.StartsWith("System.", System.StringComparison.Ordinal) ? name.Substring(7, lt - 7) : name.Substring(0, lt);
                if (gn == "ValueTuple" && (args.Count > 8 || args.Count == 8 && !args[7].TrimStart().StartsWith("System.ValueTuple<", StringComparison.Ordinal))) // 8 or more elements: the rest in a nested tuple (Rest)
                    return ResolveType("System.ValueTuple<" + string.Join(",", args.GetRange(0, 7)) + ",System.ValueTuple<" + string.Join(",", args.GetRange(7, args.Count - 7)) + ">>");
                if (args.Count == 1 && (gn == "ReadOnlySpan" || gn == "Span"))
                {
                    // spans in scripts: ReadOnlySpan<char> is a ReadOnlyMemory<char> (strings and char arrays without a copy),
                    // other spans are arrays (a span variable / parameter: array, offset and length, Parser.SpanVar)
                    var et = ResolveType(args[0]);
                    return et == typeof(char) && gn[0] == 'R' ? typeof(ReadOnlyMemory<char>) : et?.MakeArrayType();
                }
                var def = ResolveType(name.Substring(0, lt) + "`" + args.Count);
                if (def == null || !def.IsGenericTypeDefinition) return null;
                var targs = new Type[args.Count];
                var sargs = new Type[args.Count];
                string?[]? names = null; // (int a, int b): the elements' names
                for (int i = 0; i < args.Count; i++)
                {
                    var a = args[i];
                    int h = a.LastIndexOf('#');
                    if (h > a.LastIndexOf('>')) { (names ??= new string?[args.Count])[i] = a.Substring(h + 1); a = a.Substring(0, h); }
                    if ((sargs[i] = ResolveTypeArg(a)!) == null) return null;
                    targs[i] = ScriptTypes.Erase(sargs[i]); // List<Enemy>: of ScriptObject
                }
                try { return ScriptGenericType.Of(def.MakeGenericType(targs), sargs, names); } // (remembers Enemy, the names: Unerase)
                catch (ArgumentException) { return null; } // constraint violation
            }
            var kw = Parser.TypeKeyword(name);
            if (kw != null) return kw;
            if (_classes.TryGetValue(name, out var sc)) return sc;
            // a `using` wins over a registered simple name (two exported types may share it: UnityEngine / System.Numerics Vector3)
            // (only the script's `using`s and the parameter / result namespaces: the default ones must not hide a registered type)
            if (name.IndexOf('.') < 0)
                foreach (var ns in _usings)
                    if (_ownUsings.Contains(ns) && FindType(ns + "." + name) is Type t) return t;
            if (SlimBindings.Types.TryGetValue(name, out var reg)) return reg;
            if (name.IndexOf('.') >= 0 && FindType(name) is Type full) return full;
            foreach (var ns in _usings)
                if (FindType(ns + "." + name) is Type u) return u;
            return null;
        }

        /// <summary>The '>' of "A&lt;..&gt;.Nested" (a type nested in a generic type, no more type arguments after it), or null.</summary>
        static int? NestedOfGeneric(string name)
        {
            int depth = 0;
            for (int i = 0; i < name.Length; i++)
            {
                if (name[i] == '<') depth++;
                else if (name[i] == '>' && --depth == 0 && i + 1 < name.Length && name[i + 1] == '.' && name.IndexOf('<', i) < 0) return i + 1;
            }
            return null;
        }

        // delegate types declared with default values, by name: their type (ResolveType) is the Func / Action named after them
        readonly Dictionary<string, List<Expr?>> _delegateDefaults = new Dictionary<string, List<Expr?>>();
        List<Expr?>? DelegateDefaults(Type dt) => dt is ScriptGenericType { Alias: { } a } && _delegateDefaults.TryGetValue(a, out var d) ? d : null;

        static List<string> SplitTypeArgs(string s)
        {
            var r = new List<string>();
            int depth = 0, start = 0;
            for (int i = 0; i < s.Length; i++)
            {
                if (s[i] == '<') depth++;
                else if (s[i] == '>') depth--;
                else if (s[i] == ',' && depth == 0) { r.Add(s.Substring(start, i - start)); start = i + 1; }
            }
            r.Add(s.Substring(start));
            return r;
        }

        Type ResolveTypeOrThrow(string name, int pos)
        {
            var t = ResolveType(name) ?? throw new SlimCsException($"型 '{name}' が見つかりません", pos);
            if (!IsSupported(t)) throw new SlimCsException($"型 '{t}' は使えません", pos);
            return t;
        }

        /// <summary>A name that is not a local: a type or a namespace prefix.</summary>
        /// <summary>The hidden field of the relay whose host type has member name (sct's class or a base), or null.</summary>
        static string? RelayMember(ScriptClassType sct, string name)
        {
            foreach (var (h, f) in sct.Class.AllRelays())
                if (h.GetMember(name, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.FlattenHierarchy).Length > 0) return f;
            return null;
        }

        static Type? FirstRelay(ScriptClassType sct) { foreach (var (h, _) in sct.Class.AllRelays()) return h; return null; }

        /// <summary>names.Select(..) of a class with a host base: the relay whose type an extension method of that name takes.</summary>
        string? RelayForExtension(ScriptClassType sct, string name)
        {
            if (FirstRelay(sct) == null || !(FindExtensions(name) is { Count: > 0 } exts)) return null;
            foreach (var (h, f) in sct.Class.AllRelays())
                foreach (var m in exts)
                {
                    var p0 = m.GetParameters()[0].ParameterType;
                    if (p0.ContainsGenericParameters ? Unify(p0, h, new Dictionary<Type, Type>()) : p0.IsAssignableFrom(h)) return f;
                }
            return null;
        }

        /// <summary>A static one of the script function's overloads (no `this` first) takes n arguments.</summary>
        bool StaticTakes(string name, int n)
        {
            var names = _overloads.TryGetValue(name, out var ovs) ? ovs : new List<string> { name };
            foreach (var o in names)
                if (TakesArgs1(o, n) && _locals.TryGetValue(o, out var l) && l.Func?.ParamNames is { } pn && (pn.Length == 0 || pn[0] != "this")) return true;
            return false;
        }

        /// <summary>A bare name in a method of a class with a host base, that the host base has: this.`relayK.name.</summary>
        MemberExpr? RelayName(NameExpr n)
        {
            if (!_locals.TryGetValue("this", out var self) || !(self.Type is ScriptClassType sct) || RelayMember(sct, n.Name) is not string f) return null;
            return new MemberExpr { Pos = n.Pos, Target = new MemberExpr { Pos = n.Pos, Target = new NameExpr { Pos = n.Pos, Name = "this" }, Name = f }, Name = n.Name };
        }

        Type BindNonLocalName(NameExpr n)
        {
            if (RelayName(n) is MemberExpr via && ResolveType(n.Name) == null) { n.Via = via; return n.Type = Bind(via); }
            if (ResolveType(n.Name) is Type t)
            {
                n.M = Mem(MemberKind.Type, t);
                return n.Type = TTypeRef;
            }
            if (IsNamespace(n.Name))
            {
                n.M = Mem(MemberKind.Namespace, n.Name);
                return n.Type = TNamespace;
            }
            throw new SlimCsException($"'{n.Name}' が見つかりません (変数でも型でもありません。ホストから渡す値は、Parse の前に SetGlobal で登録します)", n.Pos);
        }

        static Member? MemberOf(Expr e) => e is NameExpr n ? n.M : e is MemberExpr m ? m.M : null;

        Type BindMember(MemberExpr m)
        {
            var tt = Bind(m.Target);
            RenameMember(m, tt);
            tt = Bind(m.Target); // (t.Item9: now t.Rest)
            var tm = MemberOf(m.Target);
            if (tt == TNamespace)
            {
                var full = tm!.Namespace + "." + m.Name;
                if (FindType(full) is Type t) { m.M = Mem(MemberKind.Type, t); return m.Type = TTypeRef; }
                if (IsNamespace(full)) { m.M = Mem(MemberKind.Namespace, full); return m.Type = TNamespace; }
                throw new SlimCsException($"名前空間 '{tm.Namespace}' に '{m.Name}' がありません", m.Pos);
            }
            bool isStatic = tt == TTypeRef;
            if (tt == TMethodGroup) throw new SlimCsException("メソッドの名前にメンバーはありません", m.Pos);
            if (tt is ScriptClassType sct) return BindScriptMember(m, sct);
            return BindHostMember(m, tt, tm, isStatic);
        }

        /// <summary>Names that mean another member: a deconstruction's ItemK of a KeyValuePair (Key / Value), a tuple element's name (ItemK).</summary>
        void RenameMember(MemberExpr m, Type tt)
        {
            if (m.Decon && ScriptTypes.Erase(tt) is { IsGenericType: true } kvt && kvt.GetGenericTypeDefinition() == typeof(KeyValuePair<,>))
                m.Name = m.Name == "Item1" ? "Key" : m.Name == "Item2" ? "Value" : m.Name; // var (k, v) = kv
            else if (m.Decon && ScriptTypes.Erase(tt) is var dt && dt.GetField(m.Name) == null && dt.GetProperty(m.Name) == null && !(ScriptTypes.IsTuple(dt) && dt.GetGenericArguments().Length == 8))
                throw new SlimCsException($"{Name(tt)} は分解できません (分解できるのはタプルと KeyValuePair です。Deconstruct メソッドには対応していません)", m.Pos);
            // t.x of a tuple (int x, int y): Item1
            if (tt is ScriptGenericType { Names: { } tn } && System.Array.IndexOf(tn, m.Name) is int ti && ti >= 0)
            {
                Undo(UndoKind.MemberName, m, m.Name);
                m.Name = "Item" + (ti + 1);
            }
            // t.Item8 (or a later element's name) of a tuple of 8 or more: t.Rest.Item1
            if (ScriptTypes.Erase(tt) is { IsGenericType: true } lt8 && lt8.GetGenericTypeDefinition() == typeof(ValueTuple<,,,,,,,>) && lt8.GetField(m.Name) == null
                && (m.Name.StartsWith("Item", StringComparison.Ordinal) && int.TryParse(m.Name.Substring(4), out int k8) && k8 >= 8 || !m.Name.StartsWith("Item", StringComparison.Ordinal)))
            {
                Undo(UndoKind.MemberTarget, m, m.Target);
                Undo(UndoKind.MemberName, m, m.Name);
                var rest = new MemberExpr { Pos = m.Pos, Target = m.Target, Name = "Rest" };
                m.Target = rest;
                if (m.Name.StartsWith("Item", StringComparison.Ordinal) && int.TryParse(m.Name.Substring(4), out int k9)) m.Name = "Item" + (k9 - 7);
                var rt = Bind(rest);
                RenameMember(m, rt);
            }
        }

        /// <summary>A field / property of a script object (a value struct's field at its offset), or the host base's member through the relay.</summary>
        Type BindScriptMember(MemberExpr m, ScriptClassType sct)
        {
            if (sct.Class.Fields.TryGetValue(m.Name, out var sf))
            {
                // a value struct's field: a struct field at its byte offset ((T)cell.Value of a ref parameter: the cell's BitsN itself)
                if (sct.Class.Value != null && m.Target is CastExpr vc && ReferenceEquals(Bind(vc.Operand), sct.Class.Value)) { Undo(UndoKind.MemberTarget, m, vc); m.Target = vc.Operand; }
                m.M = sct.Class.Value != null ? new Member { Kind = MemberKind.StructField, Field = new ScriptValueField(sf, sct), Offset = sf.Offset } : Mem(MemberKind.ScriptField, sf);
                return m.Type = sf.Type;
            }
            if (sct.Class.Props.TryGetValue(m.Name, out var sp)) { m.M = Mem(MemberKind.ScriptProperty, sp); return m.Type = sp.Type; }
            if (sct.Class.MethodIndex.ContainsKey(m.Name)) throw new SlimCsException($"メソッド '{m.Name}' は呼び出してください", m.Pos);
            if (RelayMember(sct, m.Name) is string rf)
            {
                // a member of the host base: on the relay
                var t0 = m.Target; Undo(UndoKind.MemberTarget, m, t0);
                m.Target = new MemberExpr { Pos = m.Pos, Target = t0, Name = rf };
                return BindMember(m);
            }
            throw new SlimCsException($"{sct.Name} に '{m.Name}' はありません", m.Pos);
        }

        /// <summary>A host type's member: array Length, T?.HasValue / Value, a field / constant, a property, a method group (also an
        /// extension method), a nested type; a constant IL2CPP stripped.</summary>
        Type BindHostMember(MemberExpr m, Type tt, Member? tm, bool isStatic)
        {
            var owner = isStatic ? tm!.StaticType! : tt;
            // private members too (a script is the host's own code)
            var flags = BindingFlags.Public | BindingFlags.NonPublic | (isStatic ? BindingFlags.Static : BindingFlags.Instance);

            if (!isStatic && owner.IsArray && m.Name == "Length")
            {
                m.M = ArrayLengthMember;
                return m.Type = TInt;
            }
            if (!isStatic && IsNullable(owner) && m.Name != "HasValue" && m.Name != "Value" && m.Name != "GetValueOrDefault" && Nullable.GetUnderlyingType(ScriptTypes.Erase(owner)) is Type nu && (nu.GetMember(m.Name).Length > 0 || NonNullable(tt) is ScriptGenericType { Names: { } nn } && Array.IndexOf(nn, m.Name) >= 0))
            {
                // t.Item1 of a (a, b)?: t.Value.Item1 (a positional pattern tests t != null first)
                Undo(UndoKind.MemberTarget, m, m.Target);
                m.Target = new MemberExpr { Pos = m.Pos, Target = m.Target, Name = "Value" };
                return Bind(m);
            }
            if (!isStatic && IsNullable(owner) && (m.Name == "HasValue" || m.Name == "Value"))
            {
                bool has = m.Name == "HasValue";
                m.M = (has ? NullableHasValueMember : NullableValueMember);
                return m.Type = has ? TBool : tt is ScriptGenericType ? NonNullable(tt) : Nullable.GetUnderlyingType(owner)!;
            }
            if (owner.IsInterface && !isStatic) owner = InterfaceDeclaring(owner, m.Name);
            var field = FindField(owner, m.Name, flags);
            if (field != null)
            {
                if (field.IsLiteral)
                {
                    m.M = new Member { Kind = MemberKind.Const, ConstValue = field.GetRawConstantValue() };
                    return m.Type = field.FieldType;
                }
                if (!IsSupported(field.FieldType)) throw new SlimCsException($"フィールドの型 '{field.FieldType}' は使えません", m.Pos);
                if (!isStatic && IsStruct(owner))
                    m.M = new Member { Kind = MemberKind.StructField, Field = field, Offset = SlimBindings.OffsetOf(owner, field) };
                else
                    m.M = Mem(MemberKind.Field, field, isStatic);
                return m.Type = TupleNames(isStatic ? field.FieldType : UneraseField(field, tt), field);
            }
            var prop = FindProperty(owner, m.Name, flags);
            if (prop != null && prop.GetIndexParameters().Length == 0)
            {
                if (!IsSupported(prop.PropertyType)) throw new SlimCsException($"プロパティの型 '{prop.PropertyType}' は使えません", m.Pos);
                m.M = Mem(MemberKind.Property, prop, isStatic);
                return m.Type = TupleNames(Unerase(prop.PropertyType, isStatic ? null : tt, prop.GetGetMethod(true)), prop);
            }
            if (MethodsNamed(owner, flags, m.Name).Length > 0)
            {
                m.M = Mem(MemberKind.MethodGroup, owner, isStatic);
                return m.Type = TMethodGroup;
            }
            if (isStatic && owner.GetNestedType(m.Name, BindingFlags.Public | BindingFlags.NonPublic) is Type nested)
            {
                m.M = Mem(MemberKind.Type, nested);
                return m.Type = TTypeRef;
            }
            if (!isStatic && FindExtensions(m.Name) is { Count: > 0 } ext)
            {
                m.M = new Member { Kind = MemberKind.MethodGroup, DeclaringType = owner, Extensions = ext };
                return m.Type = TMethodGroup;
            }
            if (isStatic && StrippedConst(owner, m.Name) is object known)
            {
                m.M = new Member { Kind = MemberKind.Const, ConstValue = known };
                return m.Type = known.GetType();
            }
            throw new SlimCsException($"{owner.FullName} に '{m.Name}' がありません (拡張メソッドなら、その名前空間を using してください。IL2CPP のビルドで削除された可能性もあります)", m.Pos);
        }

        /// <summary>
        /// Constants of the core library that IL2CPP's stripping removes (a const field has no code, so nothing keeps its metadata):
        /// Math.PI, int.MaxValue, float.Epsilon... Looked up only when reflection does not find the field.
        /// </summary>
        static object? StrippedConst(Type owner, string name)
        {
            if (owner == typeof(Math)) return name == "PI" ? Math.PI : name == "E" ? (object)Math.E : null;
            if (owner == typeof(MathF)) return name == "PI" ? MathF.PI : name == "E" ? (object)MathF.E : null;
            if (name == "MaxValue")
                return owner == TInt ? int.MaxValue : owner == TLong ? long.MaxValue : owner == TFloat ? float.MaxValue : owner == TDouble ? double.MaxValue
                    : owner == TByte ? byte.MaxValue : owner == TSByte ? sbyte.MaxValue : owner == TShort ? short.MaxValue : owner == TUShort ? ushort.MaxValue
                    : owner == TUInt ? uint.MaxValue : owner == TULong ? ulong.MaxValue : owner == TChar ? (object)char.MaxValue : null;
            if (name == "MinValue")
                return owner == TInt ? int.MinValue : owner == TLong ? long.MinValue : owner == TFloat ? float.MinValue : owner == TDouble ? double.MinValue
                    : owner == TByte ? byte.MinValue : owner == TSByte ? sbyte.MinValue : owner == TShort ? short.MinValue : owner == TUShort ? ushort.MinValue
                    : owner == TUInt ? uint.MinValue : owner == TULong ? ulong.MinValue : owner == TChar ? (object)char.MinValue : null;
            if (owner == TFloat)
                return name == "Epsilon" ? float.Epsilon : name == "NaN" ? float.NaN : name == "PositiveInfinity" ? float.PositiveInfinity
                    : name == "NegativeInfinity" ? (object)float.NegativeInfinity : null;
            if (owner == TDouble)
                return name == "Epsilon" ? double.Epsilon : name == "NaN" ? double.NaN : name == "PositiveInfinity" ? double.PositiveInfinity
                    : name == "NegativeInfinity" ? (object)double.NegativeInfinity : null;
            return null;
        }

        // Members by name, private ones included. Reflection on a derived type does not return the private members of its
        // base types, so those are looked up type by type.
        static FieldInfo? FindField(Type owner, string name, BindingFlags flags)
        {
            for (Type? t = owner; t != null; t = t.BaseType)
                if (t.GetField(name, flags | BindingFlags.DeclaredOnly) is FieldInfo f) return f;
            return owner.GetField(name, flags | BindingFlags.FlattenHierarchy);
        }

        [ThreadStatic] static Dictionary<(Type, string, BindingFlags), PropertyInfo?>? _propCache; // runtime types' (GetProperties makes an array per call)

        static PropertyInfo? FindProperty(Type owner, string name, BindingFlags flags)
        {
            if (owner.GetType() != RuntimeTypeType) return FindPropertyCore(owner, name, flags);
            var map = _propCache ??= new Dictionary<(Type, string, BindingFlags), PropertyInfo?>();
            if (!map.TryGetValue((owner, name, flags), out var p)) map[(owner, name, flags)] = p = FindPropertyCore(owner, name, flags);
            return p;
        }

        static PropertyInfo? FindPropertyCore(Type owner, string name, BindingFlags flags)
        {
            for (Type? t = owner; t != null; t = t.BaseType)
                foreach (var p in t.GetProperties(flags | BindingFlags.DeclaredOnly))
                    if (p.Name == name && p.GetIndexParameters().Length == 0) return p;
            if (owner.IsInterface) return owner.GetProperty(name, flags);
            return null;
        }

        // Member descriptors are never changed once made: one per (kind, member) for a compile instead of one per use
        static readonly Member ArrayLengthMember = new Member { Kind = MemberKind.ArrayLength };
        static readonly Member NullableHasValueMember = new Member { Kind = MemberKind.NullableHasValue };
        static readonly Member NullableValueMember = new Member { Kind = MemberKind.NullableValue };
        Dictionary<(MemberKind, object, bool), Member>? _members;

        Member Mem(MemberKind kind, object key, bool isStatic = false)
        {
            var map = _members ??= new Dictionary<(MemberKind, object, bool), Member>();
            if (map.TryGetValue((kind, key, isStatic), out var m)) return m;
            m = new Member { Kind = kind, IsStatic = isStatic };
            switch (kind)
            {
                case MemberKind.Type: m.StaticType = (Type)key; break;
                case MemberKind.Namespace: m.Namespace = (string)key; break;
                case MemberKind.ScriptField: m.SField = (ScriptField)key; break;
                case MemberKind.ScriptProperty: m.SProp = (ScriptProp)key; break;
                case MemberKind.Property: m.Property = (PropertyInfo)key; break;
                case MemberKind.Field: m.Field = (FieldInfo)key; break;
                case MemberKind.MethodGroup: m.DeclaringType = (Type)key; break;
                default: throw new InvalidOperationException(kind.ToString());
            }
            map[(kind, key, isStatic)] = m;
            return m;
        }

        [ThreadStatic] static Dictionary<Type, MethodInfo?>? _invokes;

        /// <summary>t.GetMethod("Invoke") per thread (a search by name: once per function and pass before, slow on IL2CPP).</summary>
        internal static MethodInfo? InvokeOf(Type t)
        {
            if (t is ScriptGenericType) t = t.UnderlyingSystemType; // (its Invoke is the runtime type's: the cache keeps no script type)
            var map = _invokes ??= new Dictionary<Type, MethodInfo?>();
            if (!map.TryGetValue(t, out var m)) map[t] = m = t.GetMethod("Invoke");
            return m;
        }

        // MakeGenericType, per thread (no lock): the delegate type of every script function was made again in each pass,
        // and on IL2CPP that is a search of the metadata
        [ThreadStatic] static Dictionary<(Type, Type, Type?, Type?, Type?), Type>? _generics;

        internal static Type Generic(Type open, params Type[] args)
        {
            if (args.Length > 4) return open.MakeGenericType(args);
            var key = (open, args[0], args.Length > 1 ? args[1] : null, args.Length > 2 ? args[2] : null, args.Length > 3 ? args[3] : null);
            var map = _generics ??= new Dictionary<(Type, Type, Type?, Type?, Type?), Type>();
            if (!map.TryGetValue(key, out var t)) map[key] = t = open.MakeGenericType(args);
            return t;
        }

        // per thread: the lock of a shared one was 12% of a large compile (Monitor.Enter_Slowpath)
        [ThreadStatic] static Dictionary<MethodBase, ParameterInfo[]>? _paramCache;

        /// <summary>m.GetParameters(), cached (it copies the array on every call). Shared: do not change it.</summary>
        internal static ParameterInfo[] Params(MethodBase m)
        {
            var map = _paramCache ??= new Dictionary<MethodBase, ParameterInfo[]>();
            if (!map.TryGetValue(m, out var ps)) map[m] = ps = m.GetParameters();
            return ps;
        }

        static readonly Dictionary<(Type, BindingFlags, string), MethodInfo[]> MethodsByName = new Dictionary<(Type, BindingFlags, string), MethodInfo[]>();

        /// <summary>AllMethods named name, cached (Type.GetMethods makes a new array of all of them on every call).</summary>
        static MethodInfo[] MethodsNamed(Type owner, BindingFlags flags, string name)
        {
            // a script type is not kept here (it keeps its program): a construction's methods are its runtime type's
            if (owner is ScriptGenericType) owner = owner.UnderlyingSystemType;
            else if (owner is ScriptClassType || owner is ScriptArrayType) { var l0 = new List<MethodInfo>(); foreach (var m in AllMethods(owner, flags)) if (m.Name == name) l0.Add(m); return l0.ToArray(); }
            lock (MethodsByName)
            {
                if (MethodsByName.TryGetValue((owner, flags, name), out var r)) return r;
                var l = new List<MethodInfo>();
                foreach (var m in AllMethods(owner, flags)) if (m.Name == name) l.Add(m);
                return MethodsByName[(owner, flags, name)] = l.ToArray();
            }
        }

        static IEnumerable<MethodInfo> AllMethods(Type owner, BindingFlags flags)
        {
            foreach (var m in owner.GetMethods(flags)) yield return m;
            for (Type? t = owner.BaseType; t != null; t = t.BaseType)
                foreach (var m in t.GetMethods(flags | BindingFlags.DeclaredOnly))
                    if (m.IsPrivate) yield return m;
        }

        /// <summary>The interface (owner or one it inherits) that declares a member named name.</summary>
        static Type InterfaceDeclaring(Type owner, string name)
        {
            if (owner.GetMember(name, BindingFlags.Public | BindingFlags.Instance).Length > 0) return owner;
            foreach (var i in owner.GetInterfaces())
                if (i.GetMember(name, BindingFlags.Public | BindingFlags.Instance).Length > 0) return i;
            return owner;
        }

        // ---------------- extension methods ----------------

        static Dictionary<string, List<MethodInfo>>? _extIndex; // "namespace|name" -> methods
        static readonly HashSet<System.Reflection.Assembly> _extSeen = new HashSet<System.Reflection.Assembly>();
        static volatile bool _extNewAssembly; // an assembly loaded after the index was made (AssemblyLoad)

        static void IndexExtensions(System.Reflection.Assembly asm)
        {
            if (asm.IsDynamic || !_extSeen.Add(asm)) return;
            Type[] types;
            try { types = asm.GetExportedTypes(); } catch { return; }
            foreach (var t in types)
            {
                if (!(t.IsSealed && t.IsAbstract) || t.IsGenericType || t.IsNested) continue;
                if (!t.IsDefined(typeof(System.Runtime.CompilerServices.ExtensionAttribute), false)) continue;
                foreach (var mi in t.GetMethods(BindingFlags.Public | BindingFlags.Static))
                {
                    if (!mi.IsDefined(typeof(System.Runtime.CompilerServices.ExtensionAttribute), false)) continue;
                    var key = (t.Namespace ?? "") + "|" + mi.Name;
                    if (!_extIndex!.TryGetValue(key, out var list)) _extIndex[key] = list = new List<MethodInfo>();
                    list.Add(mi);
                }
            }
        }

        /// <summary>
        /// Extension methods named name in the usings' namespaces. The index covers the loaded assemblies and those they reference
        /// (System.Linq before anything has called Enumerable), and takes in assemblies loaded later.
        /// </summary>
        List<MethodInfo> FindExtensions(string name)
        {
            lock (TypeCache)
            {
                if (_extIndex == null)
                {
                    _extIndex = new Dictionary<string, List<MethodInfo>>();
                    AppDomain.CurrentDomain.AssemblyLoad += (_, _) => _extNewAssembly = true;
                    var loaded = AppDomain.CurrentDomain.GetAssemblies();
                    foreach (var asm in loaded) IndexExtensions(asm);
                    foreach (var asm in loaded)
                    {
                        if (asm.IsDynamic) continue;
                        System.Reflection.AssemblyName[] refs;
                        try { refs = asm.GetReferencedAssemblies(); } catch { continue; }
                        foreach (var rn in refs)
                            try { IndexExtensions(System.Reflection.Assembly.Load(rn)); } catch { }
                    }
                    _extNewAssembly = false;
                }
                else if (_extNewAssembly)
                {
                    _extNewAssembly = false;
                    foreach (var asm in AppDomain.CurrentDomain.GetAssemblies()) IndexExtensions(asm);
                }
                var r = new List<MethodInfo>();
                foreach (var ns in _usings)
                    if (_extIndex.TryGetValue(ns + "|" + name, out var l)) r.AddRange(l);
                if (_extIndex.TryGetValue("SlimCs.Spans|" + name, out var sl)) r.AddRange(sl); // ReadOnlySpan<char>'s (CharSpans)
                return r;
            }
        }

        /// <summary>Closes generic candidates with explicit or inferred type arguments.</summary>
        List<MethodInfo> Expand(IEnumerable<MethodInfo> methods, Type[]? explicitArgs, List<Expr> args)
        {
            var cands = new List<MethodInfo>();
            foreach (var m in methods)
            {
                if (!m.IsGenericMethodDefinition) { if (explicitArgs == null) cands.Add(m); continue; }
                var targs = explicitArgs ?? InferTypeArgs(m, args);
                if (targs == null || targs.Length != m.GetGenericArguments().Length) continue;
                for (int i = 0; i < targs.Length; i++) if (ScriptTypes.IsScript(targs[i])) targs[i] = ScriptTypes.Erase(targs[i]); // (Array.Sort(N[], .., IComparer<N>): over ScriptObject)
                try { cands.Add(m.MakeGenericMethod(targs)); }
                catch (ArgumentException) { } // constraint violation
            }
            return cands;
        }

        // ---------------- overload resolution ----------------

        int ArgScore(Expr arg, ParameterInfo p)
        {
            var param = p.ParameterType;
            if (param.IsByRef)
            {
                var et = param.GetElementType()!;
                if (!IsSupported(et)) return -1;
                if (!(arg is RefArgExpr ra)) return p.IsIn ? ArgScore(arg, et) : -1; // `in` may be passed by value
                if (ra.Mod != (p.IsOut ? "out" : p.IsIn ? "in" : "ref") && !(p.IsIn && ra.Mod == "ref")) return -1; // (`ref readonly`: Volatile.Read(ref x))
                if (ra.Operand == null)
                {
                    if (ra.DeclVar) return 3;
                    var dt = ra.DeclType ?? ResolveType(ra.DeclTypeName!);
                    return dt == et ? 3 : -1;
                }
                var ot = Bind(ra.Operand);
                return ot == et || ot is ScriptClassType && ScriptTypes.Erase(ot) == et ? 3 : -1; // (ref a script object: as a ScriptObject)
            }
            if (arg is RefArgExpr) return -1;
            if (arg is LambdaExpr lam) return LambdaFits(lam, param) ? (lam.IsAsync && InvokeOf(param)?.ReturnType == TVoid ? 1 : 2) : -1; // (an async lambda: Task over void, as C#)
            return ArgScore(arg, param);
        }

        // the return type a lambda's body has with given parameter types (null: it did not compile with them)
        Dictionary<LambdaExpr, List<(Type[] Params, Type? Ret)>>? _lamReturns;

        /// <summary>
        /// A lambda for a delegate whose Invoke returns a value: scored by what its body returns with the delegate's parameter
        /// types (Sum(x => x.Area()) with a double body picks Func&lt;T, double&gt;, not the first of the Sum overloads).
        /// </summary>
        int LambdaScore(LambdaExpr lam, ParameterInfo p)
        {
            var param = p.ParameterType;
            var inv = InvokeOf(param)!; // the real delegate type's (a script type stands for ScriptObject / BitsN in it)
            if (inv.ReturnType == TVoid) return 2;
            var ps = Params(inv);
            var types = new Type[ps.Length];
            var want = inv.ReturnType;
            for (int i = 0; i < ps.Length; i++) types[i] = ps[i].ParameterType;
            // List<C>.Sort / Enumerable.Sum(List<C>, ..): the script's types (C, not ScriptObject) as the binder sees them later
            if (p.Member is MethodInfo pm)
            {
                var owner = pm.IsStatic ? (pm.IsDefined(typeof(System.Runtime.CompilerServices.ExtensionAttribute), false) && _pickArgs is { Count: > 0 } pa ? pa[0].Type : null) : _pickOwner;
                if (owner != null && Unerase(param, owner, pm, p.Position) is ScriptGenericType dt)
                {
                    for (int i = 0; i < ps.Length; i++) types[i] = Unerase(ps[i].ParameterType, dt, inv, i);
                    want = Unerase(want, dt, inv);
                }
            }
            var cache = (_lamReturns ??= new Dictionary<LambdaExpr, List<(Type[], Type?)>>()).TryGetValue(lam, out var l) ? l : _lamReturns[lam] = new List<(Type[], Type?)>();
            Type? ret = null; bool found = false;
            foreach (var (cps, cr) in cache) if (System.Linq.Enumerable.SequenceEqual(cps, types)) { ret = cr; found = true; break; }
            if (!found)
            {
                try { ret = InferLambdaReturn(lam, types); } catch (SlimCsException) { ret = null; }
                cache.Add((types, ret));
            }
            if (ret == null) return 2; // it does not compile with these types: left to the binder as before
            if (ret == want || ret is ScriptClassType && ScriptTypes.Erase(ret) == want) return 3; // (Task.Run(() => new C()): Func<ScriptObject>)
            return ret == TVoid || !(ImplicitlyConvertible(ret, want) || ret == TNull && IsRef(want)) ? -1 : 1;
        }

        int ArgScore(Expr arg, Type param)
        {
            var at = Bind(arg);
            if (at == param) return 3;
            if (IsBoxing(at, param)) return 0; // boxing loses to every other conversion
            if (ImplicitlyConvertible(at, param) || ConstFits(arg, param)) return 1;
            return -1;
        }

        /// <summary>
        /// The best candidate for the arguments. When none takes them as written, the ones that do with their optional
        /// parameters left out, then with a params array: args is then rewritten to the full list (defaults / new T[] { ... }).
        /// </summary>
        T? PickOverload<T>(IEnumerable<T> candidates, List<Expr> args) where T : MethodBase
        {
            var list = candidates as IList<T> ?? candidates.ToList();
            for (int i = 0; i < args.Count; i++)
            {
                if (args[i] is NameExpr fn && _locals.TryGetValue(fn.Name, out var fl) && fl.Func != null && !_overloads.ContainsKey(fn.Name))
                {
                    // F (a script function) where another delegate type is expected (Converter<int, string> of a Func<int, string>): a lambda calling it
                    foreach (var cand in list)
                    {
                        var cps = Params(cand);
                        if (i >= cps.Length || !typeof(Delegate).IsAssignableFrom(cps[i].ParameterType) || cps[i].ParameterType.ContainsGenericParameters) continue;
                        var pt = cps[i].ParameterType;
                        if (pt == fl.Type || !(InvokeOf(pt) is MethodInfo pinv) || Params(pinv).Length != Params(InvokeOf(fl.Type)!).Length || pt == typeof(Delegate)) break;
                        var lam = new LambdaExpr { Pos = fn.Pos, DelegateType = pt };
                        var call = new CallExpr { Pos = fn.Pos, Callee = new NameExpr { Pos = fn.Pos, Name = fn.Name } };
                        foreach (var pp in Params(pinv)) { var pn = "$mg" + _hidden++; lam.Params.Add((pn, null, pp.ParameterType, fn.Pos)); call.Args.Add(new NameExpr { Pos = fn.Pos, Name = pn }); }
                        lam.Body = call;
                        Undo(UndoKind.ListItem, args, args[i], i); args[i] = lam;
                        break;
                    }
                    continue;
                }
                if (args[i] is MemberExpr { Type: var hmt, M: { Kind: MemberKind.MethodGroup, Extensions: null } } hm && hmt == TMethodGroup)
                {
                    // int.Parse / ScriptTypes.Erase (a host method group) where a delegate is expected: (p..) => int.Parse(p..)
                    foreach (var cand in list)
                    {
                        var cps = Params(cand);
                        if (i >= cps.Length || !typeof(Delegate).IsAssignableFrom(cps[i].ParameterType) || cps[i].ParameterType.ContainsGenericParameters || cps[i].ParameterType == typeof(Delegate)) continue;
                        var pt = cps[i].ParameterType;
                        if (!(InvokeOf(pt) is MethodInfo pinv)) break;
                        var lam = new LambdaExpr { Pos = hm.Pos, DelegateType = pt };
                        var call = new CallExpr { Pos = hm.Pos, Callee = new MemberExpr { Pos = hm.Pos, Target = hm.Target, Name = hm.Name } };
                        foreach (var pp in Params(pinv)) { var pn = "$mg" + _hidden++; lam.Params.Add((pn, null, pp.ParameterType, hm.Pos)); call.Args.Add(new NameExpr { Pos = hm.Pos, Name = pn }); }
                        lam.Body = call;
                        Undo(UndoKind.ListItem, args, args[i], i); args[i] = lam;
                        break;
                    }
                    continue;
                }
                if (!(args[i] is MemberExpr { Type: null })) continue;
                // a script method group: the delegate type of the first candidate with a delegate parameter there
                foreach (var cand in list)
                {
                    var cps = Params(cand);
                    if (i >= cps.Length || !typeof(Delegate).IsAssignableFrom(cps[i].ParameterType)) continue;
                    if (ScriptMethodGroup(args[i], cps[i].ParameterType) is LambdaExpr mgl) { Undo(UndoKind.ListItem, args, args[i], i); args[i] = mgl; }
                    break;
                }
            }
            for (int i = 0; i < args.Count; i++)
            {
                // (brk, null, n) to a (Label, Label, int) parameter: its nulls take the element types
                if (!(args[i] is TupleExpr { Type: null } te)) continue;
                foreach (var cand in list)
                {
                    var cps = Params(cand);
                    if (i < cps.Length && ScriptTypes.IsTuple(cps[i].ParameterType) && !cps[i].ParameterType.ContainsGenericParameters && cps[i].ParameterType.GetGenericArguments().Length == te.Elems.Count)
                    {
                        TargetLambda(te, cps[i].ParameterType);
                        te.Target = cps[i].ParameterType; // ((s, new NewExpr(..), p) to a (string, Expr?, int): of that type)
                        break;
                    }
                }
            }
            var saved = _pickArgs; _pickArgs = args;
            try { return PickExact<T>(list, args) ?? PickExpanded<T>(list, args, false) ?? PickExpanded<T>(list, args, true); } // (explicit: SlimCs makes a copy per type argument it sees)
            finally { _pickArgs = saved; }
        }

        // while PickOverload scores candidates: the arguments, and the receiver's type of an instance method (LambdaScore)
        List<Expr>? _pickArgs;
        Type? _pickOwner;

        T? PickExpanded<T>(IList<T> candidates, List<Expr> args, bool paramsForm) where T : MethodBase
        {
            T? best = null;
            int bestScore = -1;
            foreach (var c in candidates)
            {
                if (c.IsGenericMethodDefinition) continue;
                var ps = Params(c);
                int fixedCount;
                Type? elem = null;
                if (paramsForm)
                {
                    if (ps.Length == 0 || !ps[ps.Length - 1].IsDefined(typeof(ParamArrayAttribute), false) || args.Count < ps.Length - 1) continue;
                    fixedCount = ps.Length - 1;
                    elem = ps[fixedCount].ParameterType.GetElementType()!;
                    if (!IsSupported(elem)) continue;
                }
                else
                {
                    if (args.Count >= ps.Length) continue;
                    bool optional = true;
                    for (int i = args.Count; i < ps.Length && optional; i++) optional = ps[i].IsOptional && IsSupported(ps[i].ParameterType);
                    if (!optional) continue;
                    fixedCount = args.Count;
                }
                int score = 0;
                for (int i = 0; i < args.Count && score >= 0; i++)
                {
                    int s;
                    if (i < fixedCount)
                    {
                        var p = ps[i];
                        if (!p.ParameterType.IsByRef && !IsSupported(p.ParameterType)) s = -1; // (a pointer is not supported)
                        else s = ArgScore(args[i], p);
                    }
                    else s = args[i] is RefArgExpr || args[i] is LambdaExpr ? -1 : ArgScore(args[i], elem!);
                    score = s < 0 ? -1 : score + s;
                }
                if (score > bestScore) { best = c; bestScore = score; }
            }
            if (best == null) return null;
            var bps = Params(best);
            if (paramsForm)
            {
                int n = bps.Length - 1;
                var arr = new NewArrayExpr { Pos = args.Count > n ? args[n].Pos : 0, Elem = bps[n].ParameterType.GetElementType(), Init = args.GetRange(n, args.Count - n) };
                args.RemoveRange(n, args.Count - n);
                args.Add(arr);
            }
            else
                for (int i = args.Count; i < bps.Length; i++) args.Add(DefaultArg(bps[i]));
            return best;
        }

        /// <summary>The expression for a parameter's default value.</summary>
        static Expr DefaultArg(ParameterInfo p)
        {
            var t = p.ParameterType;
            object? v = p.HasDefaultValue ? p.DefaultValue : null;
            if (v == null || v is DBNull || v is Missing) return new TypeExpr { T = t, Default = true };
            if (t.IsEnum) return new CastExpr { To = t, Operand = Lit(ConstOf(Enum.ToObject(t, v), t)) };
            if (v.GetType() != t && Num(t) > 0) v = Convert.ChangeType(v, t, System.Globalization.CultureInfo.InvariantCulture);
            return Lit(v);
        }

        static LitExpr Lit(object v) => new LitExpr { Value = v, Type = v.GetType() };

        /// <summary>The message for a call nothing fits: the argument types and the candidates.</summary>
        string NoMatch(string what, List<Expr> args, IEnumerable<MethodBase> candidates)
        {
            var types = new List<string>();
            foreach (var a in args)
            {
                string t;
                try { t = a is LambdaExpr ? "ラムダ" : a is RefArgExpr ra ? ra.Mod + " " + (ra.Operand != null ? Name(Bind(ra.Operand)) : "var") : Name(Bind(a)); }
                catch (SlimCsException) { t = "?"; }
                types.Add(t);
            }
            var list = string.Join("\n  ", candidates.Select(m => m.ToString()));
            return $"{what}({string.Join(", ", types)}) に合うものがありません。候補:\n  {(list == "" ? "(なし: 拡張メソッドなら、その名前空間を using してください。IL2CPP のビルドで削除された可能性もあります)" : list)}";
        }

        /// <summary>
        /// Between two candidates that take the arguments equally well: a is better when each of its parameter types is the same as
        /// b's or converts to it (float is better than double, a class better than its base), or when b is generic and a is not.
        /// </summary>
        static bool Better(MethodBase a, MethodBase b)
        {
            var pa = Params(a); var pb = Params(b);
            bool better = false;
            for (int i = 0; i < pa.Length; i++)
            {
                Type ta = pa[i].ParameterType, tb = pb[i].ParameterType;
                if (ta == tb) continue;
                if (ta.IsByRef || tb.IsByRef) return false;
                bool ab = StdImplicit(ta, tb), ba = StdImplicit(tb, ta);
                if (ab && !ba) better = true;
                else return false;
            }
            if (!better && a is MethodInfo ma && b is MethodInfo mb && ma.IsGenericMethod && mb.IsGenericMethod)
            {
                // the same parameter types once closed: the more specific definition, as C# (Run<T>(Func<Task<T>>) over Run<T>(Func<T>))
                var da = Params(ma.GetGenericMethodDefinition()); var db = Params(mb.GetGenericMethodDefinition());
                bool more = false;
                for (int i = 0; i < da.Length; i++)
                {
                    int c = MoreSpecific(da[i].ParameterType, db[i].ParameterType);
                    if (c < 0) return false;
                    if (c > 0) more = true;
                }
                return more;
            }
            return better || (b.IsGenericMethod && !a.IsGenericMethod);
        }

        /// <summary>1: x is more specific than y (y a type parameter where x is not, or so in an argument), -1: less, 0: neither.</summary>
        static int MoreSpecific(Type x, Type y)
        {
            if (x.IsGenericParameter) return y.IsGenericParameter ? 0 : -1;
            if (y.IsGenericParameter) return 1;
            if (x.IsGenericType && y.IsGenericType && x.GetGenericTypeDefinition() == y.GetGenericTypeDefinition())
            {
                var xa = x.GetGenericArguments(); var ya = y.GetGenericArguments();
                int r = 0;
                for (int i = 0; i < xa.Length; i++)
                {
                    int c = MoreSpecific(xa[i], ya[i]);
                    if (c != 0) { if (r != 0 && r != c) return 0; r = c; }
                }
                return r;
            }
            return 0;
        }

        T? PickExact<T>(IList<T> candidates, List<Expr> args) where T : MethodBase
        {
            T? best = null;
            int bestScore = -1;
            List<T>? tied = null; T? tie0 = null;
            for (int ci = 0; ci < candidates.Count; ci++) // (an index, not foreach: an IList enumerator is a heap object)
            {
                var c = candidates[ci];
                if (c.IsGenericMethodDefinition) continue;
                var ps = Params(c);
                if (ps.Length != args.Count) continue;
                int score = 0;
                for (int i = 0; i < ps.Length; i++)
                {
                    var p = ps[i]; var a = args[i];
                    if (!p.ParameterType.IsByRef && !IsSupported(p.ParameterType)) { score = -1; break; } // (a pointer is not supported)
                    int s = ArgScore(a, p);
                    if (s < 0) { score = -1; break; }
                    score += s;
                }
                if (score < 0) continue;
                // the candidates tied at the best score: a list only from the second one (most calls have one candidate)
                if (score > bestScore) { tie0 = c; if (tied != null) { tied.Clear(); tied.Add(c); } }
                else if (score == bestScore) { if (tied == null) { tied = new List<T> { tie0! }; } tied.Add(c); }
                if (score > bestScore || (score == bestScore && Better(c, best!))) { best = c; bestScore = score; }
            }
            // candidates that differ only in what a lambda argument returns (Sum(x => ..) for int / long / float / double):
            // the lambda's body decides (compiling it is costly, so only for such ties)
            if (tied != null && tied.Count > 1 && args.Exists(a => a is LambdaExpr))
            {
                T? pick = null; int pickScore = -1;
                foreach (var c in tied)
                {
                    var ps = Params(c);
                    int score = 0;
                    for (int i = 0; i < ps.Length && score >= 0; i++)
                        if (args[i] is LambdaExpr lam) { int s = LambdaScore(lam, ps[i]); score = s < 0 ? -1 : score + s; }
                    if (score > pickScore || (score == pickScore && score >= 0 && Better(c, pick!))) { pick = c; pickScore = score; }
                }
                if (pick != null) best = pick;
            }
            return best;
        }

        static bool HasNamed(CallExpr c)
        {
            foreach (var a in c.Args) if (a is NamedArgExpr) return true;
            return false;
        }

        /// <summary>
        /// f(a, name: v, ...): the arguments in the parameters' order (names: the parameters'), the ones left out from defaults
        /// (defaultOf: null when a parameter has none). False when a name or a required parameter does not fit.
        /// </summary>
        static bool PlaceNamed(List<Expr> args, IList<string> names, Func<int, Expr?> defaultOf, out List<Expr> placed)
        {
            var at = new Expr?[names.Count];
            placed = new List<Expr>();
            int k = 0;
            for (; k < args.Count && !(args[k] is NamedArgExpr); k++) { if (k >= at.Length) return false; at[k] = args[k]; }
            for (; k < args.Count; k++)
            {
                if (!(args[k] is NamedArgExpr na)) return false; // (positional after named: not handled)
                int i = names.IndexOf(na.Name);
                if (i < 0 || at[i] != null) return false;
                at[i] = na.Value;
            }
            int last = at.Length - 1;
            while (last >= 0 && at[last] == null && defaultOf(last) != null) last--; // trailing defaults: left out (the call fills them)
            for (int i = 0; i <= last; i++)
            {
                var e = at[i] ?? defaultOf(i);
                if (e == null) return false;
                placed.Add(e);
            }
            return true;
        }

        /// <summary>A script function's call with named arguments: in its parameters' order.</summary>
        void NamedToScript(CallExpr c, LambdaInfo f, int skip)
        {
            if (!HasNamed(c) || f.ParamNames == null) return;
            var names = new List<string>(f.ParamNames);
            if (!PlaceNamed(c.Args, names, i => f.Defaults != null && i < f.Defaults.Length ? f.Defaults[i] : null, out var placed))
                throw new SlimCsException("名前付き引数が引数に合いません", c.Pos);
            Snap(c); c.Args.Clear(); c.Args.AddRange(placed);
        }

        /// <summary>A host method's call with named arguments: the first overload whose parameter names take them, in its order.</summary>
        void NamedToHost(CallExpr c, IEnumerable<MethodBase> methods, int skip)
        {
            if (!HasNamed(c)) return;
            foreach (var m in methods)
            {
                var ps = m.GetParameters();
                var names = new List<string>(); for (int i = 0; i < skip; i++) names.Add("\0this" + i);
                foreach (var p in ps) names.Add(p.Name ?? "");
                if (PlaceNamed(c.Args, names, i => i >= skip && ps[i - skip].IsOptional ? DefaultArg(ps[i - skip]) : null, out var placed))
                {
                    Snap(c); c.Args.Clear(); c.Args.AddRange(placed);
                    return;
                }
            }
            throw new SlimCsException("名前付き引数が引数に合いません", c.Pos);
        }

        Type BindCall(CallExpr c)
        {
            if (HasNamed(c) && c.Callee is NameExpr nfn && !_overloads.ContainsKey(nfn.Name) && _locals.TryGetValue(nfn.Name, out var nfl) && nfl.Func is LambdaInfo nf) NamedToScript(c, nf, 0);
            RewriteCallee(c);
            if (!(c.Callee is MemberExpr callee) || Bind(callee) != TMethodGroup) return BindInvoke(c); // d(args) == d.Invoke(args)
            return BindMethodCall(c, callee);
        }

        /// <summary>Calls that mean something else: script extension methods, object's methods on a script object, an enum's HasFlag,
        /// base.M, a relay's members, a script object's methods (the local function "Class.M" with the receiver first), an extension
        /// method named like a property.</summary>
        /// <summary>"Class.member" (a script class's function name), made once per class and member: method calls on script
        /// objects built it several times each (Unity Profiler: RewriteCallee among the compile's top allocation sites).</summary>
        static string Qual(ScriptType t, string member)
        {
            var q = t.Quals ??= new Dictionary<string, string>();
            if (!q.TryGetValue(member, out var s)) q[member] = s = t.Name + "." + member;
            return s;
        }

        void RewriteCallee(CallExpr c)
        {
            // x.M(...) of a script extension method (when x's type has no member M)
            if (c.Callee is MemberExpr em && _scriptExt.TryGetValue(em.Name, out var extFn) && Bind(em.Target) is Type ett && !IsMarker(ett)
                && !(ett is ScriptClassType esc && esc.Class.MethodOwner(em.Name) != null) && (ett is ScriptClassType || ett.IsArray || ett.GetMember(em.Name).Length == 0))
            {
                Snap(c);
                c.Args.Insert(0, em.Target);
                c.Callee = new NameExpr { Pos = em.Pos, Name = extFn };
            }
            if ((c.Callee is MemberExpr { Name: "Equals", Target: NameExpr { Name: "this" } } || c.Callee is NameExpr { Name: "Equals" } && !_locals.ContainsKey("Equals")) && c.Args.Count == 2)
            {
                // Equals(a, b) inside a class (often in a static operator ==): object's static Equals, as in C#
                Snap(c);
                c.Callee = new MemberExpr { Pos = c.Callee.Pos, Target = new NameExpr { Pos = c.Callee.Pos, Name = "System.Object" }, Name = "Equals" };
            }
            if (c.Callee is MemberExpr { Name: "GetType" or "GetHashCode" or "Equals" } gt && c.Args.Count == (gt.Name == "Equals" ? 1 : 0)
                && Bind(gt.Target) is ScriptClassType gsc && gsc.Class.MethodOwner(gt.Name) == null)
            {
                // object's methods on a script object the class does not declare: ScriptRelays.TypeOf / HashOf / EqualsOf (x, ...)
                Snap(c);
                c.Args.Insert(0, gt.Target);
                c.Callee = new MemberExpr { Pos = gt.Pos, Target = new NameExpr { Pos = gt.Pos, Name = "SlimCs.ScriptRelays" }, Name = gt.Name == "GetType" ? "TypeOf" : gt.Name == "GetHashCode" ? "HashOf" : "EqualsOf" };
            }
            if (c.Callee is MemberExpr { Name: "GetType" } gto && c.Args.Count == 0 && Bind(gto.Target) is Type gtt && (gtt == typeof(object) || gtt.IsInterface && !(gtt is ScriptClassType)))
            {
                // o.GetType() of an object / interface that may hold a script object: its script type, as x.GetType() of the class gives
                Snap(c);
                c.Args.Insert(0, gto.Target);
                c.Callee = new MemberExpr { Pos = gto.Pos, Target = new NameExpr { Pos = gto.Pos, Name = "SlimCs.ScriptRelays" }, Name = "TypeOf" };
            }
            if (c.Callee is MemberExpr { Name: "Invariant", Target: NameExpr { Name: "FormattableString" or "System.FormattableString" } } fi && c.Args.Count == 1 && c.Args[0] is BinaryExpr or LitExpr or CallExpr)
            {
                // FormattableString.Invariant($"..."): the interpolated string itself (scripts make it a string; numbers in the current culture)
                Snap(c);
                c.Callee = new MemberExpr { Pos = fi.Pos, Target = new NameExpr { Pos = fi.Pos, Name = "System.String" }, Name = "Concat" };
            }
            if (c.Callee is MemberExpr { Name: "Slice" } ssl && (c.Args.Count == 1 || c.Args.Count == 2) && Bind(ssl.Target) == TString)
            {
                // s.Slice(a, n) of a ReadOnlySpan<char> (a string in scripts): Substring
                Snap(c);
                c.Callee = new MemberExpr { Pos = ssl.Pos, Target = ssl.Target, Name = "Substring" };
            }
            if (c.Callee is MemberExpr { Name: "HasFlag" } hf && c.Args.Count == 1 && Bind(hf.Target) == TInt)
            {
                // a script enum is an int: ScriptRanges.HasFlag(e, f)
                Snap(c);
                c.Args.Insert(0, hf.Target);
                c.Callee = new MemberExpr { Pos = hf.Pos, Target = new NameExpr { Pos = hf.Pos, Name = "SlimCs.ScriptRanges" }, Name = "HasFlag" };
            }
            // base.M(args): this, the nearest declaration above this class (no virtual dispatch)
            if (c.Callee is MemberExpr { Target: NameExpr { Name: "base" } bn } bm)
            {
                var self = new NameExpr { Pos = bn.Pos, Name = "this" };
                if (Bind(self) is ScriptClassType rbt && rbt.Class.Base?.MethodOwner(bm.Name) == null && RelayMember(rbt, "Base" + bm.Name) is string brf)
                {
                    // base.M(..) of a host base: the relay's BaseM(..) (it calls base.M; a virtual call would come back here)
                    Snap(c);
                    c.Callee = new MemberExpr { Pos = bm.Pos, Target = new MemberExpr { Pos = bm.Pos, Target = self, Name = brf }, Name = "Base" + bm.Name };
                }
                else if (Bind(self) is ScriptClassType rbt2 && rbt2.Class.Base?.MethodOwner(bm.Name) == null && RelayMember(rbt2, bm.Name) is string brf2)
                {
                    // base.M(..) of a relay without BaseM (a collection's Add: not virtual): the relay's own M
                    Snap(c);
                    c.Callee = new MemberExpr { Pos = bm.Pos, Target = new MemberExpr { Pos = bm.Pos, Target = self, Name = brf2 }, Name = bm.Name };
                }
                else
                {
                    if (!(Bind(self) is ScriptClassType bt) || bt.Class.Base?.MethodOwner(bm.Name) is not ScriptType bo)
                        throw new SlimCsException($"base.{bm.Name} が見つかりません", bm.Pos);
                    Snap(c);
                    c.Args.Insert(0, self);
                    c.HasThis = true;
                    c.Callee = new NameExpr { Pos = bm.Pos, Name = Qual(bo, bm.Name) };
                }
            }
            if (c.Callee is NameExpr rcn && !_locals.ContainsKey(rcn.Name) && !_globals.ContainsKey(rcn.Name) && !_overloads.ContainsKey(rcn.Name) && RelayName(rcn) is MemberExpr rnm)
            {
                Snap(c); c.Callee = rnm; // Fire() in a class with a host base: the relay's
            }
            if (c.Callee is MemberExpr rsm && Bind(rsm.Target) is ScriptClassType rst && rst.Class.MethodOwner(rsm.Name) == null && !rst.Class.Fields.ContainsKey(rsm.Name)
                && !rst.Class.Props.ContainsKey(rsm.Name) && (RelayMember(rst, rsm.Name) ?? RelayForExtension(rst, rsm.Name)) is string rmf)
            {
                var t0 = rsm.Target; Undo(UndoKind.MemberTarget, rsm, t0);
                rsm.Target = new MemberExpr { Pos = rsm.Pos, Target = t0, Name = rmf }; // obj.Fire(): the relay's
            }
            // obj.M(args) on a script object: the local function "Class.M" with the receiver first
            if (c.Callee is MemberExpr stm && stm.Target is NameExpr { Name: "this" } && Bind(stm.Target) is ScriptClassType stt && stt.Class.MethodOwner(stm.Name) is ScriptType sto
                && !TakesArgs(Qual(sto, stm.Name), c.Args.Count + 1) && StaticTakes(Qual(sto, stm.Name), c.Args.Count))
            {
                // E(a, b) in an instance method, of a static E beside an instance one: the static function
                Snap(c); c.Callee = new NameExpr { Pos = stm.Pos, Name = Qual(sto, stm.Name) };
            }
            if (c.Callee is MemberExpr sm && Bind(sm.Target) is ScriptClassType smt && smt.Class.MethodOwner(sm.Name) is ScriptType owner)
            {
                // an overload only a base declares (D overrides Add(a, b, c); B also has Add(a, b)): the nearest class taking these
                for (var ob = owner; ob != null && !TakesArgs(Qual(ob, sm.Name), c.Args.Count + 1); ob = ob.Base?.MethodOwner(sm.Name))
                    if (ob.Base?.MethodOwner(sm.Name) is ScriptType nb && TakesArgs(Qual(nb, sm.Name), c.Args.Count + 1)) { owner = nb; break; }
                Snap(c);
                c.Args.Insert(0, sm.Target);
                c.HasThis = true;
                c.Callee = new NameExpr { Pos = sm.Pos, Name = Qual(owner, sm.Name) };
                if (HasNamed(c) && !_overloads.ContainsKey(Qual(owner, sm.Name)) && _locals.TryGetValue(Qual(owner, sm.Name), out var nml) && nml.Func is LambdaInfo nmf) NamedToScript(c, nmf, 1);
                // default arguments before the branches copy them (each override gets every argument)
                if (!_overloads.ContainsKey(Qual(owner, sm.Name)) && _locals.TryGetValue(Qual(owner, sm.Name), out var vl) && vl.Func?.Defaults is Expr?[] vdefs)
                    for (int i = c.Args.Count; i < vdefs.Length && vdefs[i] != null; i++) c.Args.Add(vdefs[i]!);
                if (!_overloads.ContainsKey(Qual(owner, sm.Name)) && _locals.TryGetValue(Qual(owner, sm.Name), out var vpl) && vpl.Func is { ParamsLast: true } vpf) ExpandParams(c, vpf); // (each override gets the array)
                VirtualCall(c, smt.Class, owner, sm.Name);
            }
            if (c.Callee is MemberExpr pm && Bind(pm) is Type pmt && pmt != TMethodGroup && !typeof(Delegate).IsAssignableFrom(pmt)
                && !IsMarker(Bind(pm.Target)) && FindExtensions(pm.Name) is { Count: > 0 } pext)
            {
                // list.Count(): a property of that name exists, but the call means the extension method
                pm.M = new Member { Kind = MemberKind.MethodGroup, DeclaringType = pm.Target.Type, Extensions = pext };
                pm.Type = TMethodGroup;
            }
        }

        /// <summary>Invoking a delegate value or a script function: d(args) == d.Invoke(args).</summary>
        Type BindInvoke(CallExpr c)
        {
            if (c.Callee is NameExpr on && _overloads.TryGetValue(on.Name, out var ovs)) { Undo(UndoKind.NameName, on, on.Name); on.Name = PickScriptOverload(ovs, c.Args, c.Pos); }
            if (c.Callee is NameExpr sn && _locals.TryGetValue(sn.Name, out var sl) && sl.Func?.SpanAt is bool[] spanAt) ExpandSpanArgs(c, spanAt);
            if (c.Callee is NameExpr en && _locals.TryGetValue(en.Name, out var el) && el.Func?.ElemAt is bool[] elemAt) ExpandElemArgs(c, elemAt);
            if (c.Before == null && c.Callee is NameExpr rn && _locals.TryGetValue(rn.Name, out var rl) && rl.Func?.RefAt is Type?[] refAt) ExpandRefArgs(c, refAt);
            if (c.Callee is NameExpr pmn && _locals.TryGetValue(pmn.Name, out var pml) && pml.Func is { ParamsLast: true } pmf) ExpandParams(c, pmf); // f(a, b) of f(params T[] xs)
            if (c.Callee is NameExpr dn && _locals.TryGetValue(dn.Name, out var dl) && dl.Func?.Defaults is Expr?[] defs)
                for (int i = c.Args.Count; i < defs.Length && defs[i] != null; i++) { Snap(c); c.Args.Add(defs[i]!); } // default arguments
            if (c.Callee is NameExpr pn && _locals.TryGetValue(pn.Name, out var pending) && pending.Pending != null)
            {
                var types = new Type[c.Args.Count];
                for (int i = 0; i < types.Length; i++)
                {
                    var at = Bind(c.Args[i]);
                    if (at == TVoid || IsMarker(at)) throw new SlimCsException("値のない式です", c.Args[i].Pos);
                    types[i] = at == TNull ? typeof(object) : at;
                }
                if (types.Length != pending.Pending.Params.Count) throw new SlimCsException($"ラムダの引数は {pending.Pending.Params.Count} 個です ({types.Length} 個渡しました)", c.Pos);
                throw new LambdaHint(pending.Pending.Pos, types);
            }
            if (c.Callee is NameExpr sfn && _locals.TryGetValue(sfn.Name, out var sfl) && sfl.Func?.SigParams is Type[] ssig)
                for (int i = 0; i < c.Args.Count && i < ssig.Length; i++)
                    if (c.Args[i] is LambdaExpr && ssig[i] is ScriptGenericType) TargetLambda(c.Args[i], ssig[i]); // Func<C, int> of a script function: x is a C
            var dt = Bind(c.Callee);
            if (!typeof(Delegate).IsAssignableFrom(dt) || dt == typeof(Delegate) || dt == typeof(MulticastDelegate))
                throw new SlimCsException("呼び出せるのはメソッドとデリゲートだけです", c.Pos);
            var inv = InvokeOf(dt)!;
            if (c.Args.Count < Params(inv).Length && DelegateDefaults(dt) is { } dds)
                for (int i = c.Args.Count; i < dds.Count && dds[i] != null; i++) { Snap(c); c.Args.Add(dds[i]!); } // a delegate type's default values
            if (c.Before == null)
            {
                // `delegate bool D(K k, out V v)` is Func<K, Ref<V>, bool> (Parser.DelegateDecl): `d(k, out v)` passes a cell, as to a script function
                var dps = Params(inv); Type?[]? cells = null;
                for (int i = 0; i < c.Args.Count && i < dps.Length; i++)
                    if (c.Args[i] is RefArgExpr { Mod: "out" or "ref" } && dps[i].ParameterType.IsGenericType && dps[i].ParameterType.GetGenericTypeDefinition() == typeof(Ref<>))
                        (cells ??= new Type?[dps.Length])[i] = dps[i].ParameterType.GetGenericArguments()[0];
                if (cells != null) ExpandRefArgs(c, cells);
            }
            if (PickOverload<MethodInfo>(new[] { inv }, c.Args) == null)
                throw new SlimCsException(Params(inv).Length != c.Args.Count ? $"ラムダの引数は {Params(inv).Length} 個です ({c.Args.Count} 個渡しました)" : "デリゲートの引数に合いません", c.Pos);
            if (inv.ReturnType != TVoid && !IsSupported(inv.ReturnType)) throw new SlimCsException($"戻り値の型 '{inv.ReturnType}' は使えません", c.Pos);
            FinalizeRefArgs(inv, c.Args);
            c.Method = inv;
            c.Receiver = c.Callee;
            if (c.Callee is NameExpr fn && fn.Local?.Func != null)
            {
                c.Func = fn.Local.Func; // a declared function: the callee is known now
                if (c.Func.SigParams is Type[] sig)
                {
                    // script classes in the signature: the delegate only knows ScriptObject
                    for (int i = 0; i < sig.Length; i++)
                        if (!ImplicitlyConvertible(Bind(c.Args[i]), sig[i]) && !ConstFits(c.Args[i], sig[i]))
                            throw new SlimCsException($"引数 {i + 1} は {Name(sig[i])} でなければなりません ({Name(Bind(c.Args[i]))} を渡しました)", c.Args[i].Pos);
                    return c.Type = c.Func.SigRet!;
                }
            }
            return c.Type = dt is ScriptGenericType ? Unerase(inv.ReturnType, dt, inv) : inv.ReturnType; // Func<.., C>: a C
        }

        /// <summary>A host method (or an extension method) on callee's type.</summary>
        Type BindMethodCall(CallExpr c, MemberExpr callee)
        {
            var g = callee.M!;
            var flags = BindingFlags.Public | BindingFlags.NonPublic | (g.IsStatic ? BindingFlags.Static : BindingFlags.Instance);
            Type[]? explicitArgs = null;
            if (callee.TypeArgs != null)
            {
                explicitArgs = new Type[callee.TypeArgs.Count];
                for (int i = 0; i < explicitArgs.Length; i++) explicitArgs[i] = ResolveTypeOrThrow(callee.TypeArgs[i], c.Pos);
            }
            MethodInfo? method = null;
            var savedOwner = _pickOwner;
            _pickOwner = g.IsStatic ? null : callee.Target.Type; // instance methods: the receiver's type un-erases lambda parameter types (LambdaScore)
            if (g.Extensions == null && HasNamed(c)) NamedToHost(c, MethodsNamed(g.DeclaringType!, flags, callee.Name), 0);
            if (g.Extensions == null)
                method = PickOverload<MethodInfo>(Expand(MethodsNamed(g.DeclaringType!, flags, callee.Name), explicitArgs, c.Args), c.Args);
            _pickOwner = savedOwner;
            // a span parameter matched through an implicit conversion (byte[] -> Span<byte>: a copy of the slice) passes the span itself when it can
            if (method != null && g.Extensions == null && method.GetParameters().Any(p => PtrInvokers.IsSpan(p.ParameterType))
                && SpanCall(c, MethodsNamed(g.DeclaringType!, flags, callee.Name)) is MethodInfo spm0) method = spm0;
            bool viaExtension = false;
            if (method == null && !g.IsStatic)
            {
                // receiver.M(args) == Ext.M(receiver, args) when no instance method fits
                var exts = g.Extensions ?? FindExtensions(callee.Name);
                var args2 = new List<Expr>(c.Args.Count + 1) { callee.Target };
                args2.AddRange(c.Args);
                method = PickOverload<MethodInfo>(Expand(exts, explicitArgs, args2), args2);
                if (method != null) { Snap(c); c.Args.Clear(); c.Args.AddRange(args2); viaExtension = true; }
            }
            if (method == null && g.Extensions == null && SpanCall(c, MethodsNamed(g.DeclaringType!, flags, callee.Name)) is MethodInfo spm) method = spm;
            if (method == null && g.Extensions == null && c.Args.Exists(a => !(a is LambdaExpr) && a.Type == typeof(ReadOnlyMemory<char>)))
            {
                // a host method of ReadOnlySpan<char> (int.Parse(s)): the script's span (a ReadOnlyMemory<char>) as a string
                var args2 = c.Args.ConvertAll(a => !(a is LambdaExpr) && a.Type == typeof(ReadOnlyMemory<char>) ? (Expr)new CallExpr { Pos = a.Pos, Callee = new MemberExpr { Pos = a.Pos, Target = a, Name = "ToString" } } : a);
                for (int i = 0; i < args2.Count; i++) if (!ReferenceEquals(args2[i], c.Args[i])) Bind(args2[i]);
                method = PickOverload<MethodInfo>(Expand(MethodsNamed(g.DeclaringType!, flags, callee.Name), explicitArgs, args2), args2);
                if (method != null) { Snap(c); c.Args.Clear(); c.Args.AddRange(args2); }
            }
            if (method == null) throw new SlimCsException(NoMatch(callee.Name, c.Args, g.Extensions == null ? MethodsNamed(g.DeclaringType!, flags, callee.Name) : g.Extensions), c.Pos);
            if (method.ReturnType != TVoid && !IsSupported(method.ReturnType))
                throw new SlimCsException($"戻り値の型 '{method.ReturnType}' は使えません", c.Pos);
            FinalizeRefArgs(method, c.Args, viaExtension ? c.Args[0].Type : g.IsStatic ? null : callee.Target.Type);
            c.Method = method;
            c.Receiver = g.IsStatic || viaExtension ? null : callee.Target;
            return c.Type = TupleNames(Unerase(method.ReturnType, viaExtension ? c.Args[0].Type : g.IsStatic ? null : callee.Target.Type, method, -1, ScriptMethodArgs(method, c.Args)), method);
        }

        /// <summary>
        /// Type arguments of a generic method from its (non-lambda) arguments: T, T[], and constructed types
        /// (List&lt;T&gt;, IEnumerable&lt;T&gt; matched against the argument's type, base types and interfaces).
        /// </summary>
        /// <summary>v when it is the erased form of a script type argument of an argument's type (List&lt;Enemy&gt;: ScriptObject -> Enemy).</summary>
        Type ScriptArgFor(Type v, List<Expr> args)
        {
            foreach (var a in args)
            {
                if (!(a is LambdaExpr) && a.Type is ScriptGenericType sg)
                    foreach (var x in sg.Args) if (!ReferenceEquals(x, v) && ScriptTypes.Erase(x) == v) return x;
                if (!(a is LambdaExpr) && a.Type is ScriptArrayType sa && sa.GetElementType() is Type se && !ReferenceEquals(se, v) && ScriptTypes.Erase(se) == v) return se; // (Enemy[]: x is an Enemy)
            }
            return v;
        }

        Dictionary<LambdaExpr, Type>? _lamScriptRets; // InferTypeArgs: lambdas whose bodies gave a script type

        Type[]? InferTypeArgs(MethodInfo m, List<Expr> args)
        {
            var ps = Params(m);
            if (ps.Length != args.Count) return null;
            var map = new Dictionary<Type, Type>();
            for (int i = 0; i < ps.Length; i++)
            {
                var pt = ps[i].ParameterType;
                Type at;
                if (args[i] is LambdaExpr) continue;
                if (args[i] is RefArgExpr ra)
                {
                    if (ra.Operand == null || !pt.IsByRef) continue;
                    at = Bind(ra.Operand);
                    pt = pt.GetElementType()!;
                }
                else at = Bind(args[i]);
                if (at == TMethodGroup && args[i] is MemberExpr { M: { Kind: MemberKind.MethodGroup, Extensions: null } gm } gme && pt.IsGenericType && typeof(Delegate).IsAssignableFrom(pt.GetGenericTypeDefinition()))
                {
                    // Array.ConvertAll(ts, ScriptTypes.Erase): the method of that many parameters gives TOutput (its parameters TInput)
                    var dinv = InvokeOf(pt.GetGenericTypeDefinition())!;
                    var dmap = new Dictionary<Type, Type>();
                    var defArgs = pt.GetGenericTypeDefinition().GetGenericArguments(); var useArgs = pt.GetGenericArguments();
                    for (int k = 0; k < defArgs.Length; k++) dmap[defArgs[k]] = useArgs[k];
                    MethodInfo? only = null; int found = 0;
                    var gflags = BindingFlags.Public | BindingFlags.NonPublic | (gm.IsStatic ? BindingFlags.Static : BindingFlags.Instance);
                    foreach (var cm in MethodsNamed(gm.DeclaringType!, gflags, gme.Name))
                        if (!cm.IsGenericMethodDefinition && Params(cm).Length == Params(dinv).Length) { only = cm; found++; }
                    if (found == 1)
                    {
                        var dps = Params(dinv); var cps = Params(only!);
                        for (int k = 0; k < dps.Length; k++) if (!Unify(Subst(dps[k].ParameterType, dmap)!, cps[k].ParameterType, map)) return null;
                        if (!Unify(Subst(dinv.ReturnType, dmap)!, only!.ReturnType, map)) return null;
                    }
                    continue;
                }
                if (at == TNull || IsMarker(at) || at == TVoid) continue;
                if (at is ScriptClassType rsc && FirstRelay(rsc) is Type rh) at = rh; // class Names : List<string>: as its relay (string.Join("-", names))
                if (!Unify(pt, at, map)) return null;
            }
            // lambdas: once a delegate parameter's argument types are known, bind a copy of the body to get its result
            // type (e.g. Select(l, x => x.ToString()) gives TResult = string). Repeat while that makes progress.
            for (bool progress = true; progress;)
            {
                progress = false;
                for (int i = 0; i < ps.Length; i++)
                {
                    if (!(args[i] is LambdaExpr lam) || lam.Body == null && !lam.IsAsync) continue;
                    var pt = ps[i].ParameterType;
                    if (!pt.IsGenericType || !typeof(Delegate).IsAssignableFrom(pt.GetGenericTypeDefinition())) continue;
                    var inv = InvokeOf(pt.GetGenericTypeDefinition())!;
                    var defArgs = pt.GetGenericTypeDefinition().GetGenericArguments();
                    var useArgs = pt.GetGenericArguments();
                    var dmap = new Dictionary<Type, Type>();
                    for (int k = 0; k < defArgs.Length; k++) dmap[defArgs[k]] = useArgs[k]; // Func<T, TResult> -> Func<TSource, TResult'>
                    var ips = Params(inv);
                    if (ips.Length != lam.Params.Count) return null;
                    var known = new Type[ips.Length];
                    bool ok = true;
                    for (int k = 0; k < ips.Length && ok; k++) ok = (known[k] = Subst(Subst(ips[k].ParameterType, dmap)!, map)!) != null && !known[k].ContainsGenericParameters;
                    if (!ok) continue;
                    var retT = Subst(inv.ReturnType, dmap)!;
                    if (!retT.ContainsGenericParameters || Subst(retT, map) is Type done && !done.ContainsGenericParameters) continue;
                    // the body sees the script's types (List<Enemy>: x is an Enemy, not a ScriptObject)
                    for (int k = 0; k < known.Length; k++) known[k] = ScriptArgFor(known[k], args);
                    if (_pickOwner is ScriptGenericType iog)
                    {
                        // list.ConvertAll(p => p.Name) of a List<(string Name, int Pos)>: p is the receiver's element type (its names)
                        var oe = iog.UnderlyingSystemType.GetGenericArguments();
                        for (int k = 0; k < known.Length; k++) for (int j = 0; j < oe.Length && j < iog.Args.Length; j++) if (known[k] == oe[j]) { known[k] = iog.Args[j]; break; }
                    }
                    // (an async lambda: Task / Task<T> from a compiled copy, as C#'s natural type)
                    Type? bt;
                    if (lam.IsAsync) { try { bt = InferLambdaReturn(lam, known); } catch (SlimCsException) { bt = null; } }
                    else bt = BindLambdaBodyCopy(lam, known);
                    if (bt == null || bt == TVoid) continue;
                    if (ScriptTypes.IsScript(bt)) (_lamScriptRets ??= new Dictionary<LambdaExpr, Type>())[lam] = bt; // (ScriptMethodArgs)
                    bt = ScriptTypes.Erase(bt);
                    if (!Unify(retT, bt, map)) return null;
                    progress = true;
                }
            }
            var gps = m.GetGenericArguments();
            var r = new Type[gps.Length];
            for (int i = 0; i < gps.Length; i++) if (!map.TryGetValue(gps[i], out r[i]!)) return null;
            return r;
        }

        /// <summary>t with the generic parameters in map replaced (null when one is missing).</summary>
        static Type? Subst(Type t, Dictionary<Type, Type> map)
        {
            if (t.IsGenericParameter) return map.TryGetValue(t, out var v) ? v : t;
            if (t.IsArray) return Subst(t.GetElementType()!, map)?.MakeArrayType();
            if (t.IsGenericType && t.ContainsGenericParameters)
            {
                var a = t.GetGenericArguments();
                for (int i = 0; i < a.Length; i++) a[i] = Subst(a[i], map)!;
                return t.GetGenericTypeDefinition().MakeGenericType(a);
            }
            return t;
        }

        /// <summary>Result type of an expression lambda with the given parameter types, from a throwaway copy of its body.</summary>
        Type? BindLambdaBodyCopy(LambdaExpr lam, Type[] paramTypes)
        {
            var copy = Parser.Reparse(lam);
            var saved = (_localVal, _val, _localRef, _ref);
            int mark = PushScope();
            try
            {
                for (int i = 0; i < paramTypes.Length; i++) Declare(copy.Params[i].Name, paramTypes[i], copy.Params[i].Pos).Enum ??= EnumTag(copy.Params[i].TypeName);
                return Bind(copy.Body!);
            }
            catch (SlimCsException) { return null; }
            finally
            {
                PopScope(mark);
                (_localVal, _val, _localRef, _ref) = saved;
            }
        }

        static bool Unify(Type p, Type a, Dictionary<Type, Type> map)
        {
            if (p.IsGenericParameter)
            {
                if (map.TryGetValue(p, out var prev)) return prev == a || ImplicitlyConvertible(a, prev);
                map[p] = a;
                return true;
            }
            if (!p.ContainsGenericParameters) return true; // checked later by overload resolution
            if (p.IsArray) return a.IsArray && a.GetArrayRank() == p.GetArrayRank() && Unify(p.GetElementType()!, a.GetElementType()!, map);
            if (!p.IsGenericType) return true;
            var def = p.GetGenericTypeDefinition();
            if (typeof(Delegate).IsAssignableFrom(def) && typeof(Delegate).IsAssignableFrom(a) && a.IsGenericType && a.GetGenericTypeDefinition() != def
                && InvokeOf(def) is MethodInfo pinv && InvokeOf(a) is MethodInfo ainv && Params(pinv).Length == Params(ainv).Length)
            {
                // Converter<TIn, TOut> of a Func<int, string> (a script function): by the signatures
                var dmap = new Dictionary<Type, Type>();
                var defArgs = def.GetGenericArguments(); var useArgs = p.GetGenericArguments();
                for (int k = 0; k < defArgs.Length; k++) dmap[defArgs[k]] = useArgs[k];
                var pps = Params(pinv); var aps = Params(ainv);
                for (int k = 0; k < pps.Length; k++) if (!Unify(Subst(pps[k].ParameterType, dmap)!, aps[k].ParameterType, map)) return false;
                return Unify(Subst(pinv.ReturnType, dmap)!, ainv.ReturnType, map);
            }
            foreach (var c in SelfBasesAndInterfaces(a))
                if (c.IsGenericType && c.GetGenericTypeDefinition() == def)
                {
                    var pa = p.GetGenericArguments(); var ca = c.GetGenericArguments();
                    for (int i = 0; i < pa.Length; i++) if (!Unify(pa[i], ca[i], map)) return false;
                    return true;
                }
            return false;
        }

        static IEnumerable<Type> SelfBasesAndInterfaces(Type t)
        {
            for (var b = t; b != null; b = b.BaseType) yield return b;
            foreach (var i in t.GetInterfaces()) yield return i;
            if (t is ScriptClassType sc) // the host interfaces a script class lists (passed wrapped: ScriptAdapters)
                for (var k = sc.Class; k != null; k = k.Base)
                    if (k.HostInterfaces != null) foreach (var i in k.HostInterfaces) yield return i;
        }

        Type BindNew(NewExpr n)
        {
            var t = ResolveTypeOrThrow(n.TypeName, n.Pos);
            if (t is ScriptClassType { Class: { IsStruct: true } } zst && n.Args.Count == 0 && !TakesArgs(zst.Name + "..ctor", 1))
            {
                // new S() of a struct with only constructors that take arguments: its zero value (IntoNew)
                n.Type = t;
                BindInitializer(n);
                return t;
            }
            if (t is ScriptClassType sct)
            {
                // NewObj + a call of its constructor function with the new object first
                var hole = new HoleExpr { Pos = n.Pos, Type = t };
                var call = new CallExpr { Pos = n.Pos, HasThis = true, Callee = new NameExpr { Pos = n.Pos, Name = sct.Name + "..ctor" } };
                call.Args.Add(hole);
                call.Args.AddRange(n.Args);
                n.ScriptCtor = call;
                Bind(call);
                // C(T[] d) : this(d, 0) { }: the call goes to that constructor (its arguments in order, the others without effects)
                for (int guard = 0; guard < 4 && call.Func?.ChainOnly is CallExpr ch && call.Func.ChainParams is string[] cps; guard++)
                {
                    var next = new CallExpr { Pos = call.Pos, HasThis = true, Callee = new NameExpr { Pos = call.Pos, Name = ((NameExpr)ch.Callee).Name } };
                    next.Args.Add(call.Args[0]);
                    var used = new bool[call.Args.Count];
                    int last = 0; bool ok = true;
                    for (int i = 1; i < ch.Args.Count && ok; i++)
                    {
                        if (ch.Args[i] is LitExpr lit) { next.Args.Add(new LitExpr { Pos = lit.Pos, Value = lit.Value, Type = lit.Type }); continue; }
                        int k = Array.IndexOf(cps, ((NameExpr)ch.Args[i]).Name);
                        if (k <= last || k >= call.Args.Count) { ok = false; break; }
                        last = k; used[k] = true;
                        // typed as the parameter it fills (new C(null): T[] d picks this(d, 0) as C# does, not this(C other, int))
                        var cf = call.Func!;
                        var cpt = cf.SigParams?[k] ?? Params(InvokeOf(cf.DelegateType)!)[k].ParameterType;
                        var av = call.Args[k];
                        next.Args.Add(av.Type == cpt ? av : new CastExpr { Pos = av.Pos, To = cpt, Operand = av });
                    }
                    for (int i = 1; i < call.Args.Count && ok; i++) if (!used[i] && !NoEffects(call.Args[i])) ok = false;
                    if (!ok) break;
                    Bind(next);
                    n.ScriptCtor = call = next;
                }
                n.Type = t;
                BindInitializer(n); // `{ A = 1 }`: stores into the new object after the constructor
                return t;
            }
            if ((IsStruct(t) || IsBoxed(t)) && n.Args.Count == 0) { n.Type = t; BindInitializer(n); return t; } // zero-init
            if ((t.IsPrimitive || t.IsEnum) && n.Args.Count == 0 && n.Init == null) return n.Type = t; // new int() (a generic's new T()): 0
            if (t == typeof(string))
            {
                // IL2CPP: string constructors cannot be called (by reflection or pointer: "redirected to String.CreateString")
                n.Factory = PickOverload<MethodInfo>(typeof(StringCtors).GetMethods(BindingFlags.Public | BindingFlags.Static), n.Args)
                    ?? throw new SlimCsException(NoMatch("string のコンストラクタ", n.Args, t.GetConstructors()), n.Pos);
                FinalizeRefArgs(n.Factory, n.Args);
                return n.Type = t;
            }
            n.Ctor = PickOverload<ConstructorInfo>(InternalAsms.Contains(t.Assembly) ? t.GetConstructors(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance) : t.GetConstructors(), n.Args)
                ?? throw new SlimCsException(NoMatch(t.Name + " のコンストラクタ", n.Args, t.GetConstructors()), n.Pos);
            FinalizeRefArgs(n.Ctor, n.Args);
            n.Type = t;
            BindInitializer(n);
            return t;
        }

        void BindInitializer(NewExpr n)
        {
            if (n.Init == null) return;
            n.Hole!.Type = n.Type;
            foreach (var x in n.Init) Bind(x);
        }

        /// <summary>Declares `out var` locals and checks that ref/out/in operands are variables.</summary>
        void FinalizeRefArgs(MethodBase m, List<Expr> args, Type? owner = null)
        {
            var ps = Params(m);
            var byArgs = m is MethodInfo bm ? ScriptMethodArgs(bm, args) : null; // (Array.Find(enemies, x => ...): x is an Enemy)
            for (int i = 0; i < args.Count; i++)
            {
                if (args[i] is LambdaExpr lam) { if (lam.DelegateType is ScriptGenericType sgd && ScriptTypes.Erase(sgd) == ps[i].ParameterType) continue; /* typed by a script function's signature */ lam.DelegateType = m is MethodInfo lmi ? Unerase(ps[i].ParameterType, owner, lmi, i, byArgs) : ps[i].ParameterType; continue; }
                if (!(args[i] is RefArgExpr ra) || ra.Finalized) continue;
                ra.Finalized = true;
                var et = ps[i].ParameterType.GetElementType()!;
                if (m is MethodInfo mi) et = Unerase(et, owner, mi, i, byArgs); // Dictionary<int, P>.TryGetValue(k, out var v): v is a P
                if (ra.Operand == null)
                {
                    // locals live below the temps: a declaration after temps were taken would overlap them
                    if (_val != _localVal || _ref != _localRef) throw new SlimCsException("ここでは out の変数は宣言できません (先に変数を宣言します)", ra.Pos);
                    Declare(ra.DeclName!, et, ra.Pos); // (Dictionary<string, Kind>.TryGetValue(k, out var e): e is a Kind)
                    ra.Operand = new NameExpr { Pos = ra.Pos, Name = ra.DeclName! };
                }
                Bind(ra.Operand);
                bool ok = ra.Operand is NameExpr { Local: { } } || ra.Operand is IndexExpr { Elem: { } } || TryPlace(ra.Operand, out _)
                    || ra.Operand is MemberExpr { M: { Kind: MemberKind.Field or MemberKind.ScriptField } }; // a field of an object: copied in and back
                if (!ok) throw new SlimCsException($"{ra.Mod} には代入先が必要です", ra.Operand.Pos);
                Bind(ra);
            }
        }

        /// <summary>Operand for a by-reference argument: the variable's own slot (value offset or refs index).</summary>
        int RefOperand(Expr arg, Type elem)
        {
            if (arg is RefArgExpr ra)
            {
                if (ra.Operand is NameExpr { Local: { } l }) return l.Slot;
                TryPlace(ra.Operand!, out int addr);
                return addr;
            }
            return AnyAs(arg, elem); // `in` passed by value: a temp (or read-only constant) the callee only reads
        }

        static readonly Dictionary<string, string> OpNames = new Dictionary<string, string>
        {
            ["+"] = "op_Addition", ["-"] = "op_Subtraction", ["*"] = "op_Multiply", ["/"] = "op_Division", ["%"] = "op_Modulus",
            ["&"] = "op_BitwiseAnd", ["|"] = "op_BitwiseOr", ["^"] = "op_ExclusiveOr",
            ["=="] = "op_Equality", ["!="] = "op_Inequality", ["<"] = "op_LessThan", [">"] = "op_GreaterThan",
            ["<="] = "op_LessThanOrEqual", [">="] = "op_GreaterThanOrEqual",
        };

        /// <summary>User-defined operator on either operand type (C# rules, simplified).</summary>
        MethodInfo? FindOperator(string op, Expr l, Expr r)
        {
            if (!OpNames.TryGetValue(op, out var name)) return null;
            var lt = Bind(l); var rt = Bind(r);
            List<MethodInfo>? cands = null;
            AddOperators(lt, name, ref cands);
            if (rt != lt) AddOperators(rt, name, ref cands);
            return cands == null ? null : PickOverload<MethodInfo>(cands, new List<Expr> { l, r });
        }

        static readonly Dictionary<(Type, string), MethodInfo[]> OperatorsByName = new Dictionary<(Type, string), MethodInfo[]>();

        /// <summary>t's public static methods named name (operators), cached: GetMethods made an array of all of them per binary operator.</summary>
        void AddOperators(Type t, string name, ref List<MethodInfo>? into)
        {
            if (t.IsPrimitive || t == TString || t == TNull || IsMarker(t)) return;
            MethodInfo[]? ms;
            lock (OperatorsByName)
                if (!OperatorsByName.TryGetValue((t, name), out ms))
                {
                    var found = new List<MethodInfo>();
                    foreach (var m in t.GetMethods(BindingFlags.Public | BindingFlags.Static | BindingFlags.FlattenHierarchy)) if (m.Name == name) found.Add(m);
                    OperatorsByName[(t, name)] = ms = found.ToArray();
                }
            if (ms.Length == 0) return;
            (into ??= new List<MethodInfo>()).AddRange(ms);
        }

        // ---------------- places (addressable value-type storage in the frame) ----------------

        /// <summary>Address of a value-type local or a field of one (no copy).</summary>
        bool TryPlace(Expr e, out int addr)
        {
            Bind(e);
            if (e is NameExpr n && n.Local != null && !IsRef(n.Local.Type)) { addr = n.Local.Slot; return true; }
            if (e is HoleExpr h && !IsRef(h.Type!)) { addr = h.Slot; return true; }
            if (e is MemberExpr m && m.M!.Kind == MemberKind.StructField && !IsNarrowField(m.M) && TryPlace(m.Target, out var a)) { addr = a + m.M.Offset; return true; }
            addr = -1;
            return false;
        }

        /// <summary>Address of a struct value: its place, or a temp holding it.</summary>
        int StructAddr(Expr e) => TryPlace(e, out var a) ? a : Any(e);

        // ---------------- emission ----------------

        int AnyMember(MemberExpr m)
        {
            if (m.M!.Kind == MemberKind.StructField && !IsNarrowField(m.M)) return StructAddr(m.Target) + m.M.Offset;
            int t = Temp(m.Type!);
            IntoMember(m, t);
            return t;
        }

        void IntoMember(MemberExpr m, int dst)
        {
            var mm = m.M!;
            switch (mm.Kind)
            {
                case MemberKind.Const:
                    if (dst >= 0) EmitConst(dst, ConstOf(mm.ConstValue, m.Type!), m.Type!);
                    return;
                case MemberKind.ArrayLength:
                    Emit(Op.ArrLen, dst < 0 ? Temp(TInt) : dst, Any(m.Target));
                    return;
                case MemberKind.NullableHasValue:
                    Emit(Op.IsNotNull, dst < 0 ? Temp(TBool) : dst, Any(m.Target));
                    return;
                case MemberKind.NullableValue:
                    EmitConvert(dst < 0 ? Temp(m.Type!) : dst, Any(m.Target), m.Target.Type!, m.Type!);
                    return;
                case MemberKind.StructField:
                    if (dst < 0) return;
                    if (IsNarrowField(mm)) Emit(NarrowBytes(m.Type!) == 1 ? Op.LdU8 : Op.LdU16, dst, StructAddr(m.Target) + mm.Offset);
                    else EmitMove(dst, StructAddr(m.Target) + mm.Offset, m.Type!);
                    return;
                case MemberKind.Field:
                    // a host static readonly field (TimeSpan.Zero, Vector3 statics): fixed once its class is initialized, so
                    // read now and kept as a constant. Through CallR every read boxed a value type (24 B per read).
                    if (mm.IsStatic && mm.Field!.IsInitOnly && !IsBoxed(mm.Field.FieldType) && !PtrOrRefLike(mm.Field.FieldType))
                    {
                        if (dst >= 0) EmitConst(dst, ConstOf(mm.Field.GetValue(null), m.Type!), m.Type!);
                        return;
                    }
                    EmitMemberAccess(SiteKind.FieldGet, mm.Field!, null, mm.IsStatic ? null : m.Target, null, dst < 0 ? Temp(m.Type!) : dst, m.Type!);
                    return;
                case MemberKind.ScriptProperty:
                {
                    if (!mm.SProp!.Get) throw new SlimCsException($"プロパティ '{m.Name}' は読めません (get がありません)", m.Pos);
                    // obj.get_P(): a virtual / interface property goes by the object's class (Compiler.VirtualCall)
                    var call = new CallExpr { Pos = m.Pos, Callee = new MemberExpr { Pos = m.Pos, Target = m.Target, Name = "get_" + m.Name } };
                    Bind(call);
                    Into(call, dst < 0 ? Temp(m.Type!) : dst);
                    return;
                }
                case MemberKind.ScriptField:
                {
                    var f = mm.SField!;
                    int obj = Any(m.Target);
                    if (dst < 0) dst = Temp(m.Type!);
                    bool x = !f.Inline;
                    if (f.IsRef) Emit(x ? Op.LdOFRefX : Op.LdOFRef, dst, obj, f.Offset);
                    else if (IsStruct(f.Type)) { _code.Add(ExtOp(x ? Op.LdOFSX : Op.LdOFS)); _code.Add(dst); _code.Add(obj); _code.Add(f.Offset); _code.Add(SlimBindings.SizeOf(f.Type)); _lastInc = _lastMov = -1; }
                    else Emit(Is32(f.Type) ? (x ? Op.LdOF4X : Op.LdOF4) : (x ? Op.LdOF8X : Op.LdOF8), dst, obj, f.Offset);
                    return;
                }
                case MemberKind.Property:
                    if (!mm.IsStatic && m.Target.Type == TString && m.Name == "Length") { Emit(Op.StrLen, dst < 0 ? Temp(TInt) : dst, Any(m.Target)); return; }
                    var getter = mm.Property!.GetGetMethod(true) ?? throw new SlimCsException($"プロパティ '{m.Name}' は読めません (get がありません)", m.Pos);
                    EmitCall(getter, mm.IsStatic ? null : m.Target, Array.Empty<Expr>(), dst < 0 ? Temp(m.Type!) : dst);
                    return;
            }
            throw new SlimCsException($"'{m.Name}' は値ではありません", m.Pos);
        }

        static object ConstOf(object? v, Type t)
        {
            if (t.IsEnum)
            {
                var code = Type.GetTypeCode(t);
                if (code == TypeCode.UInt64) return unchecked((long)Convert.ToUInt64(v));
                long l = Convert.ToInt64(v);
                return code == TypeCode.Int64 ? (object)l : unchecked((int)l);
            }
            return v!;
        }

        /// <summary>Whether a changed copy of the struct e evaluates to can be written back to where it came from.</summary>
        static bool CanStoreBack(Expr e)
        {
            if (e is IndexExpr) return true;
            if (!(e is MemberExpr m) || m.M == null) return false;
            switch (m.M.Kind)
            {
                case MemberKind.Field: return true;
                case MemberKind.ScriptField: return true;
                case MemberKind.ScriptProperty: return m.M.SProp!.Set;
                case MemberKind.Property: return m.M.Property!.GetSetMethod(true) != null;
                case MemberKind.StructField: return true; // its container is a place or can be stored back (checked when storing)
            }
            return false;
        }

        /// <summary>
        /// Before writing into the boxed struct a variable holds: gives the variable a box of its own (another variable, or the
        /// host, may hold the same box). Returns false when e is not a variable (its value is then a fresh box already).
        /// </summary>
        bool OwnBox(Expr e)
        {
            if (e is HoleExpr) return true; // the object being built by `new T { ... }`
            if (e is NameExpr n && n.Local != null)
            {
                if (n.Local.ReadOnly) throw new SlimCsException($"'{n.Name}' には代入できません", e.Pos);
                if (n.Name.Length == 0 || n.Name[0] != '$') Emit(Op.CloneBox, n.Local.Slot, n.Local.Slot); // hidden locals have one owner
                return true;
            }
            return false;
        }

        static bool MayMutate(MethodBase method)
        {
            if (method.IsSpecialName && method.Name.StartsWith("get_", StringComparison.Ordinal)) return false;
            if (method.IsDefined(typeof(System.Runtime.CompilerServices.IsReadOnlyAttribute), false)) return false;
            return !method.DeclaringType!.IsDefined(typeof(System.Runtime.CompilerServices.IsReadOnlyAttribute), false);
        }

        void StoreBack(Expr target, int src)
        {
            if (target is MemberExpr m) { StoreToMember(m, src); return; }
            var ix = (IndexExpr)target;
            int arr = -1, idx = -1;
            if (ix.Elem != null) (arr, idx) = ArrIdx(ix);
            StoreIndex(ix, arr, idx, src);
        }

        /// <summary>
        /// A struct in a field or an array element is a variable in C#: a method called on it changes it in place.
        /// Here the call runs on a copy, so the copy is written back (not for readonly methods and property getters).
        /// </summary>
        static bool NeedsWriteBack(Expr receiver, MethodBase method)
        {
            if (method.IsSpecialName && method.Name.StartsWith("get_", StringComparison.Ordinal)) return false;
            if (method.IsDefined(typeof(System.Runtime.CompilerServices.IsReadOnlyAttribute), false)) return false;
            if (method.DeclaringType!.IsDefined(typeof(System.Runtime.CompilerServices.IsReadOnlyAttribute), false)) return false;
            for (var e = receiver; ; )
            {
                if (e is IndexExpr ix) return ix.Elem != null;
                if (!(e is MemberExpr m) || m.M == null) return false;
                if (m.M.Kind == MemberKind.Field) return !m.M.Field!.IsInitOnly;
                if (m.M.Kind == MemberKind.ScriptField) return true;
                if (m.M.Kind == MemberKind.Property) return m.M.Property!.GetSetMethod(true) != null; // not C#: the convenient reading (as CsLite did)
                if (m.M.Kind != MemberKind.StructField) return false;
                e = m.Target;
            }
        }

        /// <summary>Stores the value of `value` (already of the member's type) into a non-local target.</summary>
        void StoreToMember(MemberExpr m, int src)
        {
            var mm = m.M!;
            switch (mm.Kind)
            {
                case MemberKind.StructField:
                    if (!TryPlace(m.Target, out var a))
                    {
                        // the struct sits in a field, a property or an element: read it, change the copy, write it back
                        // (C# does that only for variables; for a property or an indexer it is the convenient reading)
                        if (!CanStoreBack(m.Target)) throw new SlimCsException($"'{m.Name}' に代入できません (構造体が変数に入っていません)", m.Pos);
                        int copy = Temp(m.Target.Type!);
                        Into(m.Target, copy);
                        if (IsNarrowField(mm)) Emit(NarrowBytes(m.Type!) == 1 ? Op.StU8 : Op.StU16, copy + mm.Offset, src);
                        else EmitMove(copy + mm.Offset, src, m.Type!);
                        StoreBack(m.Target, copy);
                        return;
                    }
                    if (IsNarrowField(mm)) Emit(NarrowBytes(m.Type!) == 1 ? Op.StU8 : Op.StU16, a + mm.Offset, src);
                    else EmitMove(a + mm.Offset, src, m.Type!);
                    return;
                case MemberKind.Field:
                    if (!mm.IsStatic && IsBoxedStruct(Bind(m.Target)))
                    {
                        if (OwnBox(m.Target)) { EmitMemberAccess(SiteKind.FieldSet, mm.Field!, src, m.Target, null, -1, null); return; }
                        // the struct sits in a field, a property or an element: read it (a box of its own), change it, write it back
                        if (!CanStoreBack(m.Target)) throw new SlimCsException($"'{m.Name}' に代入できません (構造体が変数に入っていません)", m.Pos);
                        var hole = new HoleExpr { Pos = m.Pos, Type = m.Target.Type, Slot = Any(m.Target) };
                        EmitMemberAccess(SiteKind.FieldSet, mm.Field!, src, hole, null, -1, null);
                        StoreBack(m.Target, hole.Slot);
                        return;
                    }
                    EmitMemberAccess(SiteKind.FieldSet, mm.Field!, src, mm.IsStatic ? null : m.Target, null, -1, null);
                    return;
                case MemberKind.ScriptField:
                    EmitStoreField(Any(m.Target), mm.SField!, src);
                    return;
                case MemberKind.ScriptProperty:
                {
                    if (!mm.SProp!.Set) throw new SlimCsException($"プロパティ '{m.Name}' には代入できません (set がありません)", m.Pos);
                    var call = new CallExpr { Pos = m.Pos, Callee = new MemberExpr { Pos = m.Pos, Target = m.Target, Name = "set_" + m.Name } };
                    call.Args.Add(new HoleExpr { Pos = m.Pos, Type = mm.SProp.Type, Slot = src });
                    Bind(call);
                    Into(call, -1);
                    return;
                }
                case MemberKind.Property:
                    var setter = mm.Property!.GetSetMethod(true) ?? throw new SlimCsException($"プロパティ '{m.Name}' には代入できません (set がありません)", m.Pos);
                    EmitCallRaw(setter, mm.IsStatic ? null : m.Target, new[] { src }, -1);
                    return;
            }
            throw new SlimCsException($"'{m.Name}' には代入できません", m.Pos);
        }

        void EmitCall(MethodBase method, Expr? receiver, IList<Expr> args, int dst)
        {
            var ps = Params(method);
            var argOps = new int[args.Count];
            List<(IndexExpr Ix, int Arr, int Idx, int Tmp)>? writeBack = null;
            List<(MemberExpr M, int Tmp)>? fieldBack = null;
            for (int i = 0; i < args.Count; i++)
            {
                var pt = ps[i].ParameterType;
                if (!pt.IsByRef)
                {
                    // a lambda the method only calls while it runs (List.ForEach, Sum, ...): no closure (CompilerClosures)
                    if (args[i] is LambdaExpr && _envs.Count > 0 && KeepsNoDelegate(method)) _lamNoEscape = true;
                    argOps[i] = AnyAs(args[i], pt);
                    _lamNoEscape = false;
                    continue;
                }
                argOps[i] = RefArgOperand(args[i], pt.GetElementType()!, ref writeBack, ref fieldBack);
            }
            EmitCallRaw(method, receiver, argOps, dst);
            if (fieldBack != null || writeBack != null) CopyBack(fieldBack, writeBack);
        }

        // (EmitCall's ref arguments and their copies back, out of line: EmitCall's frame stays small while a chained
        // receiver emits, docs/PERF_NOTES.md)
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        int RefArgOperand(Expr arg, Type et, ref List<(IndexExpr Ix, int Arr, int Idx, int Tmp)>? writeBack, ref List<(MemberExpr M, int Tmp)>? fieldBack)
        {
            if (arg is RefArgExpr { Operand: IndexExpr { Elem: { } } ix } ra)
            {
                // array element: copy in, pass the copy by reference, copy back after the call
                var (arr, idx) = ArrIdx(ix);
                int tmp = Temp(et);
                var ops = ElemOps(et);
                if (ra.Mod != "out") EmitElem(ops.Ld, tmp, arr, idx, et, ix.Off);
                if (ra.Mod != "in") (writeBack ??= new List<(IndexExpr, int, int, int)>()).Add((ix, arr, idx, tmp));
                return tmp;
            }
            if (arg is RefArgExpr { Operand: MemberExpr { M: { Kind: MemberKind.Field or MemberKind.ScriptField } } fm } fra && !TryPlace(fm, out _))
            {
                // a field of an object: copy in, pass the copy by reference, copy back after the call
                int tmp = Temp(et);
                if (fra.Mod != "out") IntoMember(fm, tmp);
                if (fra.Mod != "in") (fieldBack ??= new List<(MemberExpr, int)>()).Add((fm, tmp));
                return tmp;
            }
            return RefOperand(arg, et);
        }

        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        void CopyBack(List<(MemberExpr M, int Tmp)>? fieldBack, List<(IndexExpr Ix, int Arr, int Idx, int Tmp)>? writeBack)
        {
            if (fieldBack != null) foreach (var (fm, tmp) in fieldBack) StoreToMember(fm, tmp);
            if (writeBack != null)
                foreach (var (ix, arr, idx, tmp) in writeBack) EmitElem(ElemOps(ix.Type!).St, arr, idx, tmp, ix.Type!, ix.Off);
        }

        void EmitCallRaw(MethodBase method, Expr? receiver, int[] argOps, int dst)
        {
            var ret = method is MethodInfo mi ? mi.ReturnType : method is ConstructorInfo ci ? ci.DeclaringType! : TVoid;
            bool hasRet = ret != TVoid;
            bool discard = dst < 0; // the result is not used (sb.Append(c);)
            if (hasRet && dst < 0) dst = Temp(ret);
            var ops = new List<int>();
            if (hasRet) ops.Add(dst);
            Type? recvType = null;
            Expr? writeBackTo = null; int writeBackSlot = -1;
            if (receiver != null && !(method is ConstructorInfo))
            {
                recvType = Bind(receiver);
                if (!IsRef(recvType) && !method.DeclaringType!.IsValueType)
                {
                    // a method of object / ValueType / Enum / an interface on a value: the receiver is a box
                    int boxed = Temp(typeof(object));
                    Emit(Op.Box, boxed, IsStruct(recvType) ? StructAddr(receiver) : Any(receiver), PoolIndex(ScriptTypes.Erase(recvType)));
                    ops.Add(boxed);
                }
                else if (IsBoxedStruct(recvType) && method.DeclaringType!.IsValueType && MayMutate(method) && !OwnBox(receiver) && CanStoreBack(receiver))
                {
                    writeBackTo = receiver;
                    ops.Add(writeBackSlot = Any(receiver));
                }
                else if (IsStruct(recvType) && !TryPlace(receiver, out _) && NeedsWriteBack(receiver, method))
                {
                    writeBackTo = receiver;
                    ops.Add(writeBackSlot = Any(receiver));
                }
                else
                {
                    // g(x) on a lambda variable: reading g to call it does not let the lambda escape (NoteRead)
                    var callee = method.Name == "Invoke" && typeof(Delegate).IsAssignableFrom(method.DeclaringType) ? receiver as NameExpr : null;
                    var savedCallee = _calleeRecv; _calleeRecv = callee;
                    try { ops.Add(IsStruct(recvType) ? StructAddr(receiver) : Any(receiver)); } finally { _calleeRecv = savedCallee; }
                }
                recvType = method.DeclaringType!.IsValueType ? recvType : method.DeclaringType;
                if (ListRead(method, ops, argOps)) return;
            }
            EmitCallTail(method, receiver, argOps, dst, ops, ret, hasRet, discard, recvType, writeBackTo, writeBackSlot);
        }

        /// <summary>
        /// The call itself, after the receiver (EmitCallRaw): out of line, so the frame left on the stack while a chained
        /// receiver (`s.F().G()...`) emits is EmitCallRaw's small one (docs/PERF_NOTES.md).
        /// </summary>
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        void EmitCallTail(MethodBase method, Expr? receiver, int[] argOps, int dst, List<int> ops, Type ret, bool hasRet, bool discard, Type? recvType, Expr? writeBackTo, int writeBackSlot)
        {
            ops.AddRange(argOps);
            int lambdaSkip = receiver != null ? EmitLambdaShortcut(method, ops, ret, hasRet) : -1;
            Invoker? dinv;
            if (HasBoxedTypes(method, ret, hasRet, recvType))
            {
                // boxes: an invoker unboxes arguments, boxes the result and runs a struct receiver on its box (V.R / W / Ref);
                // not a boxed by-ref argument or a T? receiver (its box is a T's: Nullable's layout is not there), nor method pointers
                if (BoxedInvokable(method, recvType) && SlimBindings.UseDelegateInvokers && (dinv = method is ConstructorInfo bc ? ManagedCtors.Get(bc) : DelegateInvokers.Get((MethodInfo)method)) != null)
                {
#if SLIMCS_PROF
                    Prof.ObjMethods[dinv] = method;
#endif
                    _code.Add(Op.CallD); _code.Add(PoolIndex(dinv)); _code.Add(ops.Count);
                }
                else EmitReflectionCall(method, ret, hasRet, recvType, ops);
            }
            else if (SlimBindings.UseGeneratedWrappers && SlimBindings.Wrappers.TryGetValue(method, out var fn))
            {
                long p = (long)fn;
#if SLIMCS_PROF
                Prof.FnMethods[p] = method;
#endif
                _code.Add(Op.CallW); _code.Add((int)p); _code.Add((int)(p >> 32)); _code.Add(ops.Count);
            }
            else if (SlimBindings.UseIl2CppMethodPointers && PtrInvokers.Get(method) is Invoker pinv) { EmitPtrCall(pinv, method, receiver, ops, ret, hasRet, discard, recvType, writeBackTo, writeBackSlot); return; }
            else if (SlimBindings.UseDelegateInvokers && (dinv = method is ConstructorInfo mc ? ManagedCtors.Get(mc) : DelegateInvokers.Get((MethodInfo)method)) != null)
            {
#if SLIMCS_PROF
                Prof.ObjMethods[dinv] = method;
#endif
                _code.Add(Op.CallD); _code.Add(PoolIndex(dinv)); _code.Add(ops.Count);
            }
            else EmitReflectionCall(method, ret, hasRet, recvType, ops);
            _code.AddRange(ops);
            _lastInc = _lastMov = -1;
            if (lambdaSkip >= 0) { _code[lambdaSkip] = _code.Count; _barrier = _code.Count; }
            if (writeBackTo != null) StoreBack(writeBackTo, writeBackSlot);
        }

        /// <summary>d(args) of a delegate value: CallL runs it in place when it turns out to be a lambda of this frame and jumps over
        /// the regular call (the returned operand is patched to the end of it), else -1.</summary>
        int EmitLambdaShortcut(MethodBase method, List<int> ops, Type ret, bool hasRet)
        {
            if (method.Name != "Invoke" || !typeof(Delegate).IsAssignableFrom(method.DeclaringType) || !SlimBindings.UseDirectLambdaCalls) return -1;
            var lps = Params(method);
            foreach (var lp in lps) if (lp.ParameterType.IsByRef) return -1;
            _code.Add(Op.CallL);
            int skip = _code.Count; _code.Add(0);
            int k = hasRet ? 1 : 0;
            _code.Add(ops[k]);
            _code.Add(hasRet ? KindCode(ret) : 0); _code.Add(hasRet ? ops[0] : 0);
            _code.Add(lps.Length);
            for (int i = 0; i < lps.Length; i++) { _code.Add(KindCode(lps[i].ParameterType)); _code.Add(ops[k + 1 + i]); }
            _lastInc = _lastMov = -1;
            return skip;
        }

        /// <summary>The element type of a script value given for a span (null: none): a span / an array / a string / a ReadOnlySpan&lt;char&gt;; readOnly: a string or ReadOnlyMemory&lt;char&gt;.</summary>
        Type? SpanSource(Expr a, out bool readOnly)
        {
            readOnly = false;
            if (a is LambdaExpr || a is RefArgExpr) return null;
            var t = a is SpanExpr se ? Bind(se.Arr) : Bind(a);
            if (t == typeof(ReadOnlyMemory<char>) || t == TString) { readOnly = true; return typeof(char); }
            return t.IsArray && t.GetArrayRank() == 1 ? ScriptTypes.Erase(t.GetElementType()!) : null;
        }

        /// <summary>
        /// A host method taking Span&lt;T&gt; / ReadOnlySpan&lt;T&gt; that no other overload matched (int.Parse(span), stream.Read(buf.AsSpan(0, n))):
        /// on IL2CPP method pointers (SpanArgs.Usable), the overload whose span parameters take the arguments' elements; its span
        /// arguments become their 16 bytes (SpanArgExpr; a span of an array is the same memory: the callee's writes show).
        /// </summary>
        MethodInfo? SpanCall(CallExpr c, IEnumerable<MethodInfo> methods)
        {
            if (!SpanArgs.Usable) return null;
            MethodInfo? best = null; int bestScore = -1;
            foreach (var m in methods)
            {
                if (m.IsGenericMethodDefinition) continue;
                var ps = m.GetParameters();
                if (ps.Length < c.Args.Count) continue;
                bool any = false, ok = true; int score = 0;
                for (int i = c.Args.Count; i < ps.Length && ok; i++) ok = ps[i].IsOptional && !PtrInvokers.IsSpan(ps[i].ParameterType); // (left out: their defaults)
                for (int i = 0; i < c.Args.Count && ok; i++)
                {
                    var pt = ps[i].ParameterType;
                    if (PtrInvokers.IsSpan(pt))
                    {
                        any = true;
                        ok = SpanSource(c.Args[i], out bool ro) == pt.GetGenericArguments()[0] && !(ro && pt.GetGenericTypeDefinition() == typeof(Span<>));
                    }
                    else if (pt.IsByRef) ok = c.Args[i] is RefArgExpr ra && (ra.Operand == null || Bind(ra.Operand) == pt.GetElementType());
                    else
                    {
                        ok = !(c.Args[i] is LambdaExpr) && (ImplicitlyConvertible(Bind(c.Args[i]), pt) || ConstFits(c.Args[i], pt));
                        if (ok && Bind(c.Args[i]) == pt) score++; // (TryWriteBytes(span, int): the int overload, not long / double)
                    }
                }
                if (!any || !ok || score <= bestScore || PtrInvokers.Get(m) == null) continue;
                best = m; bestScore = score;
            }
            if (best != null)
            {
                var m = best;
                var ps = m.GetParameters();
                Snap(c);
                for (int i = 0; i < c.Args.Count; i++)
                    if (PtrInvokers.IsSpan(ps[i].ParameterType)) c.Args[i] = new SpanArgExpr { Pos = c.Args[i].Pos, Src = c.Args[i], SpanType = ps[i].ParameterType };
                for (int i = c.Args.Count; i < ps.Length; i++) c.Args.Add(DefaultArg(ps[i]));
                return m;
            }
            return null;
        }

        /// <summary>SpanArgs.Of(...) for a span argument: (array or string, offset, length) / (a ReadOnlyMemory&lt;char&gt;).</summary>
        Expr SpanArgCall(SpanArgExpr sa)
        {
            int pos = sa.Pos;
            var elem = sa.SpanType.GetGenericArguments()[0];
            var call = new CallExpr { Pos = pos, Callee = new MemberExpr { Pos = pos, Target = new NameExpr { Pos = pos, Name = "SlimCs.SpanArgs" }, Name = !elem.IsValueType ? "OfRefs" : "Of" } };
            if (sa.Src is SpanExpr se) { call.Args.Add(se.Arr); call.Args.Add(se.Off); call.Args.Add(se.Len ?? new LitExpr { Pos = pos, Value = -1, Type = TInt }); }
            else if (sa.Src is CallExpr sl && sl.Callee is MemberExpr { Name: "Slice" } sm && sl.Args.Count is 1 or 2 && sm.Target.Type == typeof(ReadOnlyMemory<char>))
            {
                // m.Slice(a, b) as the argument: m with the range (no ReadOnlyMemory<char> box for the slice)
                call.Args.Add(sm.Target); call.Args.Add(sl.Args[0]); call.Args.Add(sl.Args.Count > 1 ? sl.Args[1] : new LitExpr { Pos = pos, Value = -1, Type = TInt });
            }
            else if (sa.Src.Type == typeof(ReadOnlyMemory<char>)) call.Args.Add(sa.Src);
            else { call.Args.Add(sa.Src); call.Args.Add(new LitExpr { Pos = pos, Value = 0, Type = TInt }); call.Args.Add(new LitExpr { Pos = pos, Value = -1, Type = TInt }); }
            Bind(call);
            return call;
        }

        bool BoxedInvokable(MethodBase method, Type? recvType)
        {
            if (recvType != null && IsNullable(recvType)) return false;
            if (method is ConstructorInfo && IsBoxed(method.DeclaringType!)) return false; // (ManagedCtors write a struct into its value slot)
            foreach (var p in Params(method)) if (p.ParameterType.IsByRef && IsBoxed(p.ParameterType.GetElementType()!)) return false;
            return true;
        }

        bool HasBoxedTypes(MethodBase method, Type ret, bool hasRet, Type? recvType)
        {
            if (hasRet && IsBoxed(ret) || recvType != null && IsBoxed(recvType)) return true;
            foreach (var bp in Params(method)) if (IsBoxed(bp.ParameterType.IsByRef ? bp.ParameterType.GetElementType()! : bp.ParameterType)) return true;
            return false;
        }

        /// <summary>CallR: MethodInfo.Invoke (the slowest path: boxes, an object[]).</summary>
        void EmitReflectionCall(MethodBase method, Type ret, bool hasRet, Type? recvType, List<int> ops)
        {
            var site = new CallSite
            {
                Kind = method is ConstructorInfo ? SiteKind.Ctor : SiteKind.Method,
                Method = method,
                ResultType = hasRet ? ret : null,
                ReceiverType = recvType,
                ArgTypes = Params(method).Select(x => x.ParameterType).ToArray(),
            };
            _code.Add(Op.CallR); _code.Add(PoolIndex(site)); _code.Add(ops.Count);
        }

        /// <summary>CallD of an IL2CPP method pointer: reference-type arguments / results travel as raw object pointers in value slots.</summary>
        void EmitPtrCall(Invoker pinv, MethodBase method, Expr? receiver, List<int> ops, Type ret, bool hasRet, bool discard, Type? recvType, Expr? writeBackTo, int writeBackSlot)
        {
            // reference-type args/results travel as raw object pointers in value slots
            bool isCtor = method is ConstructorInfo;
            int k = hasRet ? 1 : 0;
            if (recvType != null)
            {
                if (!recvType.IsValueType)
                {
                    if (receiver is CallExpr && LastPtrToRef(ops[k]) is int raw) { Emit(Op.ChkPtr, raw); ops[k] = raw; } // chained call
                    else { int t = Temp(TLong); Emit(Op.RecvPtr, t, ops[k]); ops[k] = t; }
                }
                k++;
            }
            var ps = Params(method);
            for (int i = 0; i < ps.Length; i++, k++)
                if (ps[i].ParameterType.IsByRef)
                {
                    // value-type variable: pass its frame address (unmanaged memory, never moves)
                    int tmp = Temp(TLong);
                    Emit(Op.LdAddr, tmp, ops[k]);
                    ops[k] = tmp;
                }
                else if (!ps[i].ParameterType.IsValueType)
                {
                    int tmp = Temp(TLong);
                    Emit(Op.RefToPtr, tmp, ops[k]);
                    ops[k] = tmp;
                }
            int refDst = -1;
            if (hasRet && !isCtor && !ret.IsValueType) { refDst = ops[0]; ops[0] = Temp(TLong); }
#if SLIMCS_PROF
            Prof.ObjMethods[pinv] = method;
#endif
            _code.Add(Op.CallD); _code.Add(PoolIndex(pinv)); _code.Add(ops.Count);
            _code.AddRange(ops);
            _lastInc = _lastMov = -1;
            if (refDst >= 0 && !discard) Emit(Op.PtrToRef, refDst, ops[0]); // (a discarded object result stays a raw pointer)
            if (writeBackTo != null) StoreBack(writeBackTo, writeBackSlot);
        }

        /// <summary>
        /// The instruction just emitted is `PtrToRef refSlot, raw` (an object result of a method-pointer call) and nothing
        /// jumps between: it is dropped and the raw pointer slot returned, for a receiver that is that result.
        /// </summary>
        int? LastPtrToRef(int refSlot)
        {
            int at = _code.Count - 3;
            if (at < _barrier || at < 0 || _code[at] != Op.PtrToRef || _code[at + 1] != refSlot) return null;
            int raw = _code[at + 2];
            _code.RemoveRange(at, 3);
            return raw;
        }

        /// <summary>Value kind of a CallL operand: 1 four bytes, 2 eight bytes, 3 reference, 16 + n a struct of n bytes.</summary>
        static int KindCode(Type t) => IsRef(t) ? 3 : IsStruct(t) ? 16 + SlimBindings.SizeOf(t) : Is32(t) ? 1 : 2;

        static readonly Dictionary<FieldInfo, long> StaticAddresses = new Dictionary<FieldInfo, long>();

        /// <summary>The address of a host static field's storage (found once per field), 0 when there is none.</summary>
        static long StaticAddress(FieldInfo f, Func<FieldInfo, IntPtr> addrOf)
        {
            lock (StaticAddresses)
            {
                if (!StaticAddresses.TryGetValue(f, out long a)) StaticAddresses[f] = a = (long)addrOf(f);
                return a;
            }
        }

        void EmitMemberAccess(SiteKind kind, FieldInfo field, int? valueOp, Expr? receiver, object? _, int dst, Type? resultType)
        {
            if (receiver != null && SlimBindings.UseFieldOffsets && !field.IsStatic && !field.IsLiteral)
            {
                var ft = field.FieldType;
                var rt = Bind(receiver);
                bool set = kind == SiteKind.FieldSet;
                // an object's field of a plain type: in place. (Structs kept as boxes, and writes to readonly fields, go through reflection.)
                if (!rt.IsValueType && rt != TNull && !IsBoxed(ft) && !PtrOrRefLike(ft) && !(set && field.IsInitOnly)
                    && SlimBindings.ClassFieldOffset(rt, field) is int off && off >= 0)
                {
                    int nb = NarrowBytes(ft);
                    string n = IsRef(ft) ? "Ref" : IsStruct(ft) ? "S" : nb == 1 ? "U8" : nb == 2 ? "U16" : Is32(ft) ? "4" : "8";
                    int op = set
                        ? n switch { "Ref" => Op.StFldRef, "S" => Op.StFldS, "U8" => Op.StFldU8, "U16" => Op.StFldU16, "4" => Op.StFld4, _ => Op.StFld8 }
                        : n switch { "Ref" => Op.LdFldRef, "S" => Op.LdFldS, "U8" => Op.LdFldU8, "U16" => Op.LdFldU16, "4" => Op.LdFld4, _ => Op.LdFld8 };
                    int obj = Any(receiver);
                    if (set) { _code.Add(op); _code.Add(obj); _code.Add(off); _code.Add(valueOp!.Value); }
                    else { _code.Add(op); _code.Add(dst); _code.Add(obj); _code.Add(off); }
                    if (n == "S") _code.Add(SlimBindings.SizeOf(ft));
                    _lastInc = _lastMov = -1;
                    return;
                }
            }
            if (receiver == null && field.IsStatic && !field.IsLiteral && SlimBindings.StaticFieldAddress is { } addrOf)
            {
                // a host static field in place: its storage never moves (IL2CPP: parent->static_fields + offset)
                var ft = field.FieldType;
                bool set = kind == SiteKind.FieldSet;
                if (!IsBoxed(ft) && !PtrOrRefLike(ft) && !(set && field.IsInitOnly) && StaticAddress(field, addrOf) is long a && a != 0)
                {
                    int nb = NarrowBytes(ft);
                    bool sz = false;
                    int op;
                    if (IsRef(ft)) op = set ? Op.StStRef : Op.LdStRef;
                    else if (IsStruct(ft)) { op = set ? Op.StStS : Op.LdStS; sz = true; }
                    else if (nb == 1) op = set ? Op.StStU8 : Op.LdStU8;
                    else if (nb == 2) op = set ? Op.StStU16 : Op.LdStU16;
                    else if (Is32(ft)) op = set ? Op.StSt4 : Op.LdSt4;
                    else op = set ? Op.StSt8 : Op.LdSt8;
                    if (op == Op.StStS || op == Op.StStRef) _code.Add(ExtOp(op)); else _code.Add(op);
                    if (set) { _code.Add((int)a); _code.Add((int)(a >> 32)); _code.Add(valueOp!.Value); }
                    else { _code.Add(dst); _code.Add((int)a); _code.Add((int)(a >> 32)); }
                    if (sz) _code.Add(SlimBindings.SizeOf(ft));
                    _lastInc = _lastMov = -1;
                    return;
                }
            }
            var ops = new List<int>();
            if (kind == SiteKind.FieldGet) ops.Add(dst);
            Type? recvType = null;
            if (receiver != null)
            {
                recvType = Bind(receiver);
                ops.Add(IsStruct(recvType) ? StructAddr(receiver) : Any(receiver));
            }
            if (kind == SiteKind.FieldSet) ops.Add(valueOp!.Value);
            var site = new CallSite
            {
                Kind = kind,
                Field = field,
                ResultType = kind == SiteKind.FieldGet ? field.FieldType : null,
                ReceiverType = recvType,
                ArgTypes = kind == SiteKind.FieldSet ? new[] { field.FieldType } : Type.EmptyTypes,
            };
            if (SlimBindings.UseGeneratedWrappers && SlimBindings.FieldWrappers.TryGetValue((field, kind == SiteKind.FieldSet), out var fn))
            {
                long p = (long)fn;
                _code.Add(Op.CallW); _code.Add((int)p); _code.Add((int)(p >> 32)); _code.Add(ops.Count);
            }
            else
            {
                _code.Add(Op.CallR); _code.Add(PoolIndex(site)); _code.Add(ops.Count);
            }
            _code.AddRange(ops);
            _lastInc = _lastMov = -1;
        }

        static bool IsDefaultLit(object? v) => v == null || v is false || v is 0 || v is 0L || (v is float fv && fv == 0 && !float.IsNegative(fv)) || (v is double dv && dv == 0 && !double.IsNegative(dv));

        void EmitStoreField(int obj, ScriptField f, int src)
        {
            bool x = !f.Inline;
            if (f.IsRef) Emit(x ? Op.StOFRefX : Op.StOFRef, obj, f.Offset, src);
            else if (IsStruct(f.Type)) { _code.Add(ExtOp(x ? Op.StOFSX : Op.StOFS)); _code.Add(obj); _code.Add(f.Offset); _code.Add(src); _code.Add(SlimBindings.SizeOf(f.Type)); _lastInc = _lastMov = -1; }
            else Emit(Is32(f.Type) ? (x ? Op.StOF4X : Op.StOF4) : (x ? Op.StOF8X : Op.StOF8), obj, f.Offset, src);
        }

        /// <summary>Does a value of size bytes at dst cover any of the argument slots (value ones)?</summary>
        static bool Overlaps(int[] srcs, Type[] pts, int dst, int size)
        {
            for (int i = 0; i < srcs.Length; i++) if (!IsRef(pts[i]) && srcs[i] < dst + size && srcs[i] + SlotBytes(pts[i]) > dst) return true;
            return false;
        }

        /// <summary>new C(args) of a constructor that only stores fields: the arguments (in order), the object, the field stores
        /// (a value struct: zero bytes, then the fields at their offsets).</summary>
        void NewInline(NewExpr n, CallExpr sc, List<(ScriptField Field, int Param, object? Lit)> inline, int dst, int recycle)
        {
            // the constructor expanded: arguments (in order), NewObj, the field stores
            var info = sc.Func!;
            var ps = Params(sc.Method!);
            var srcs = new int[sc.Args.Count - 1];
            var pts = new Type[srcs.Length];
            for (int i = 0; i < srcs.Length; i++)
            {
                pts[i] = info.SigParams?[i + 1] ?? ps[i + 1].ParameterType;
                srcs[i] = AnyAs(sc.Args[i + 1], pts[i]);
            }
            // straight into dst when no argument sits there (the arguments are all read before the object exists)
            int obj = dst >= 0 && Array.IndexOf(srcs, dst) < 0 ? dst : Temp(n.Type!);
            var vcls = ((ScriptClassType)n.Type!).Class;
            if (vcls.Value != null)
            {
                // a value struct: zero bytes, then the fields at their offsets
                int obj2 = dst >= 0 && Array.IndexOf(srcs, dst) < 0 && !Overlaps(srcs, pts, dst, SlimBindings.SizeOf(n.Type!)) ? dst : Temp(n.Type!);
                Emit(Op.ZeroBytes, obj2, SlotBytes(n.Type!)); // (the whole slot: a byte-sized value is read as an int)
                foreach (var (f, k, lit) in inline)
                {
                    if (k < 0 ? IsDefaultLit(lit) : sc.Args[k + 1] is LitExpr { Value: var av2 } && IsDefaultLit(av2)) continue;
                    int v;
                    if (k >= 0)
                    {
                        v = srcs[k];
                        if (pts[k] != f.Type) { int c = Temp(f.Type); EmitConvert(c, v, pts[k], f.Type); v = c; }
                    }
                    else v = AnyAs(new LitExpr { Pos = n.Pos, Value = lit, Type = lit?.GetType() ?? typeof(NullType) }, f.Type);
                    int nb = NarrowBytes(f.Type);
                    if (nb > 0) Emit(nb == 1 ? Op.StU8 : Op.StU16, obj2 + f.Offset, v);
                    else EmitMove(obj2 + f.Offset, v, f.Type);
                }
                if (dst >= 0 && dst != obj2) EmitMove(dst, obj2, n.Type!);
                return;
            }
            _recycle = recycle;
            EmitNewStruct(obj, ((ScriptClassType)n.Type!).Class);
            foreach (var (f, k, lit) in inline)
            {
                int v;
                // a new object is all zero: storing null / 0 / false is nothing
                if (k < 0 ? IsDefaultLit(lit) : sc.Args[k + 1] is LitExpr { Value: var av } && IsDefaultLit(av) && IsRef(f.Type) == (av == null)) continue;
                if (k >= 0)
                {
                    v = srcs[k];
                    if (!ReferenceEquals(pts[k], f.Type) && pts[k] != f.Type) { int c = Temp(f.Type); EmitConvert(c, v, pts[k], f.Type); v = c; }
                }
                else v = AnyAs(new LitExpr { Pos = n.Pos, Value = lit, Type = lit?.GetType() ?? typeof(NullType) }, f.Type);
                EmitStoreField(obj, f, v);
            }
            if (dst >= 0 && dst != obj) EmitMove(dst, obj, n.Type!);
        }

        void IntoNew(NewExpr n, int dst)
        {
            int recycle = _recycle; _recycle = -1; // the object made here may take the reusable box, not its arguments
            if (n.ScriptCtor == null && n.Type is ScriptClassType zs)
            {
                // new S() without a constructor: the zero value (a value struct: zero bytes; held by reference: a new object)
                int z = n.Init != null || dst < 0 ? Temp(n.Type) : dst;
                if (zs.Class.Value != null) Emit(Op.ZeroBytes, z, SlotBytes(n.Type));
                else { _recycle = recycle; EmitNewStruct(z, zs.Class); _recycle = -1; }
                if (n.Init != null) { n.Hole!.Slot = z; foreach (var x in n.Init) Into(x, -1); }
                if (dst >= 0 && dst != z) EmitMove(dst, z, n.Type);
                return;
            }
            if ((n.Type!.IsPrimitive || n.Type.IsEnum) && n.Ctor == null && n.ScriptCtor == null) { if (dst >= 0) EmitConst(dst, ConvertConstDefault(n.Type), n.Type); return; }
            if (n.ScriptCtor is CallExpr sc && n.Init == null && (sc.Func?.InlineCtor ?? ((ScriptClassType)n.Type!).Class.InlineCtor) is { } inline)
            {
                NewInline(n, sc, inline, dst, recycle);
                return;
            }
            if (n.ScriptCtor is CallExpr vcall && n.Type is ScriptClassType { Class: { Value: { } } })
            {
                // a value struct: its constructor takes a zero value and returns the made one
                var hole = (HoleExpr)vcall.Args[0];
                hole.Slot = Temp(n.Type!);
                Emit(Op.ZeroBytes, hole.Slot, SlotBytes(n.Type!));
                int res = Temp(n.Type!);
                Into(vcall, res);
                if (n.Init != null) { n.Hole!.Slot = res; foreach (var x in n.Init) Into(x, -1); }
                if (dst >= 0) EmitMove(dst, res, n.Type!);
                return;
            }
            if (n.ScriptCtor is CallExpr call)
            {
                // in a temp: dst may be a variable the arguments read
                var hole = (HoleExpr)call.Args[0];
                hole.Slot = Temp(n.Type!);
                _recycle = recycle;
                EmitNewStruct(hole.Slot, ((ScriptClassType)n.Type!).Class);
                _recycle = -1;
                Into(call, -1);
                if (n.Init != null) { n.Hole!.Slot = hole.Slot; foreach (var x in n.Init) Into(x, -1); }
                if (dst >= 0) EmitMove(dst, hole.Slot, n.Type!);
                return;
            }
            if (n.Init != null)
            {
                // built in a temp: dst may be a variable the initializer reads
                int tmp = Temp(n.Type!);
                if (n.Ctor == null && IsBoxed(n.Type!)) { EmitConst(tmp, ConvertConstDefault(n.Type!), n.Type!); Emit(Op.CloneBox, tmp, tmp); }
                else if (n.Ctor == null) Emit(Op.ZeroBytes, tmp, SlimBindings.SizeOf(n.Type!));
                else EmitCall(n.Factory ?? (MethodBase)n.Ctor, null, n.Args, tmp);
                n.Hole!.Slot = tmp;
                foreach (var x in n.Init) Into(x, -1);
                if (dst >= 0) EmitMove(dst, tmp, n.Type!);
                return;
            }
            if (dst < 0) dst = Temp(n.Type!);
            if (n.Ctor == null && IsBoxed(n.Type!)) { EmitConst(dst, ConvertConstDefault(n.Type!), n.Type!); return; }
            if (n.Factory != null) { EmitCall(n.Factory, null, n.Args, dst); return; }
            if (n.Ctor == null) { Emit(Op.ZeroBytes, dst, SlimBindings.SizeOf(n.Type!)); return; }
            EmitCall(n.Ctor, null, n.Args, dst);
        }

        /// <summary>Assignment to a field/property target (locals and struct places are handled by the caller).</summary>
        void AssignMember(AssignExpr a, MemberExpr target, int dst)
        {
            var tt = target.Type!;
            int src;
            if (a.Compound == null) src = AnyAs(a.Value, tt);
            else
            {
                var bt = a.Compound.Type!;
                int tmp = Temp(bt);
                Into(a.Compound, tmp);
                if (bt == tt) src = tmp;
                else { src = Temp(tt); CompoundConvert(a.Compound, src, tmp, tt); }
            }
            StoreToMember(target, src);
            if (dst >= 0) EmitMove(dst, src, tt);
        }
    }
}
