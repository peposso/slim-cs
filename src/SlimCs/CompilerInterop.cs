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

        readonly List<string> _usings = new List<string> { "System" };

        // ---------------- type model ----------------

        static readonly Dictionary<Type, bool> UnmanagedCache = new Dictionary<Type, bool>();

        static bool IsUnmanagedStruct(Type t)
        {
            if (!t.IsValueType || t.IsPrimitive || t.IsEnum || t.IsPointer) return false;
            // Marshal.SizeOf/OffsetOf reject generic structs: only ones with a generated layout are usable
            if (t.IsGenericType && !SlimBindings.Layouts.ContainsKey(t)) return false;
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
        static bool IsNarrowField(Member m) => m.Kind == MemberKind.StructField && (m.Field!.FieldType == TBool || m.Field.FieldType == TChar);

        /// <summary>Bytes a value of t occupies in the value area (multiple of 8).</summary>
        static int SlotBytes(Type t) => IsStruct(t) ? (SlimBindings.SizeOf(t) + 7) & ~7 : 8;

        static bool IsMarker(Type t) => t == TTypeRef || t == TNamespace || t == TMethodGroup;

        // ---------------- name resolution ----------------

        static readonly Dictionary<string, Type?> TypeCache = new Dictionary<string, Type?>();
        static HashSet<string>? _namespaces;

        static Type? FindType(string fullName)
        {
            lock (TypeCache)
            {
                if (TypeCache.TryGetValue(fullName, out var t)) return t;
                t = Type.GetType(fullName);
                if (t == null)
                    foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
                    {
                        if (asm.IsDynamic) continue;
                        t = asm.GetType(fullName);
                        if (t != null) break;
                    }
                if (t != null && (!t.IsPublic && !t.IsNestedPublic)) t = null;
                TypeCache[fullName] = t;
                return t;
            }
        }

        static bool IsNamespace(string ns)
        {
            lock (TypeCache)
            {
                if (_namespaces == null)
                {
                    _namespaces = new HashSet<string>();
                    foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
                    {
                        if (asm.IsDynamic) continue;
                        Type[] types;
                        try { types = asm.GetExportedTypes(); } catch { continue; }
                        foreach (var t in types)
                            for (var n = t.Namespace; !string.IsNullOrEmpty(n); n = n!.Contains('.') ? n.Substring(0, n.LastIndexOf('.')) : null)
                                _namespaces.Add(n!);
                    }
                }
                return _namespaces.Contains(ns);
            }
        }

        Type? ResolveType(string name)
        {
            if (name.EndsWith("[]")) return ResolveType(name.Substring(0, name.Length - 2))?.MakeArrayType();
            int lt = name.IndexOf('<');
            if (lt > 0 && name.EndsWith(">"))
            {
                var args = SplitTypeArgs(name.Substring(lt + 1, name.Length - lt - 2));
                var def = ResolveType(name.Substring(0, lt) + "`" + args.Count);
                if (def == null || !def.IsGenericTypeDefinition) return null;
                var targs = new Type[args.Count];
                for (int i = 0; i < args.Count; i++) if ((targs[i] = ResolveType(args[i])!) == null) return null;
                try { return def.MakeGenericType(targs); }
                catch (ArgumentException) { return null; } // constraint violation
            }
            var kw = Parser.TypeKeyword(name);
            if (kw != null) return kw;
            if (SlimBindings.Types.TryGetValue(name, out var reg)) return reg;
            if (name.IndexOf('.') >= 0 && FindType(name) is Type full) return full;
            foreach (var ns in _usings)
                if (FindType(ns + "." + name) is Type t) return t;
            return null;
        }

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
            var t = ResolveType(name) ?? throw new SlimCsException($"unknown type '{name}'", pos);
            if (!IsSupported(t)) throw new SlimCsException($"type '{t}' is not supported", pos);
            return t;
        }

        /// <summary>A name that is not a local: a type or a namespace prefix.</summary>
        Type BindNonLocalName(NameExpr n)
        {
            if (ResolveType(n.Name) is Type t)
            {
                n.M = new Member { Kind = MemberKind.Type, StaticType = t };
                return n.Type = TTypeRef;
            }
            if (IsNamespace(n.Name))
            {
                n.M = new Member { Kind = MemberKind.Namespace, Namespace = n.Name };
                return n.Type = TNamespace;
            }
            throw new SlimCsException($"undefined variable '{n.Name}'", n.Pos);
        }

        static Member? MemberOf(Expr e) => e is NameExpr n ? n.M : e is MemberExpr m ? m.M : null;

        Type BindMember(MemberExpr m)
        {
            var tt = Bind(m.Target);
            var tm = MemberOf(m.Target);
            if (tt == TNamespace)
            {
                var full = tm!.Namespace + "." + m.Name;
                if (FindType(full) is Type t) { m.M = new Member { Kind = MemberKind.Type, StaticType = t }; return m.Type = TTypeRef; }
                if (IsNamespace(full)) { m.M = new Member { Kind = MemberKind.Namespace, Namespace = full }; return m.Type = TNamespace; }
                throw new SlimCsException($"'{m.Name}' does not exist in namespace '{tm.Namespace}'", m.Pos);
            }
            bool isStatic = tt == TTypeRef;
            if (tt == TMethodGroup) throw new SlimCsException("method group has no members", m.Pos);
            var owner = isStatic ? tm!.StaticType! : tt;
            var flags = BindingFlags.Public | (isStatic ? BindingFlags.Static : BindingFlags.Instance);

            if (!isStatic && owner.IsArray && m.Name == "Length")
            {
                m.M = new Member { Kind = MemberKind.ArrayLength };
                return m.Type = TInt;
            }
            if (owner.IsInterface && !isStatic) owner = InterfaceDeclaring(owner, m.Name);
            var field = owner.GetField(m.Name, flags);
            if (field != null)
            {
                if (field.IsLiteral)
                {
                    m.M = new Member { Kind = MemberKind.Const, ConstValue = field.GetRawConstantValue() };
                    return m.Type = field.FieldType.IsEnum ? field.FieldType : field.FieldType;
                }
                if (!IsSupported(field.FieldType)) throw new SlimCsException($"field type '{field.FieldType}' is not supported", m.Pos);
                if (!isStatic && IsStruct(owner))
                    m.M = new Member { Kind = MemberKind.StructField, Field = field, Offset = SlimBindings.OffsetOf(owner, field) };
                else
                    m.M = new Member { Kind = MemberKind.Field, Field = field, IsStatic = isStatic };
                return m.Type = field.FieldType;
            }
            var prop = owner.GetProperty(m.Name, flags);
            if (prop != null && prop.GetIndexParameters().Length == 0)
            {
                if (!IsSupported(prop.PropertyType)) throw new SlimCsException($"property type '{prop.PropertyType}' is not supported", m.Pos);
                m.M = new Member { Kind = MemberKind.Property, Property = prop, IsStatic = isStatic };
                return m.Type = prop.PropertyType;
            }
            if (owner.GetMethods(flags).Any(x => x.Name == m.Name))
            {
                m.M = new Member { Kind = MemberKind.MethodGroup, DeclaringType = owner, IsStatic = isStatic };
                return m.Type = TMethodGroup;
            }
            if (!isStatic && FindExtensions(m.Name) is { Count: > 0 } ext)
            {
                m.M = new Member { Kind = MemberKind.MethodGroup, DeclaringType = owner, Extensions = ext };
                return m.Type = TMethodGroup;
            }
            throw new SlimCsException($"'{owner.Name}' has no public {(isStatic ? "static " : "")}member '{m.Name}'", m.Pos);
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

        /// <summary>Extension methods named `name` in the namespaces in scope (`using`).</summary>
        List<MethodInfo> FindExtensions(string name)
        {
            lock (TypeCache)
            {
                if (_extIndex == null)
                {
                    _extIndex = new Dictionary<string, List<MethodInfo>>();
                    foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
                    {
                        if (asm.IsDynamic) continue;
                        Type[] types;
                        try { types = asm.GetExportedTypes(); } catch { continue; }
                        foreach (var t in types)
                        {
                            if (!(t.IsSealed && t.IsAbstract) || t.IsGenericType || t.IsNested) continue;
                            if (!t.IsDefined(typeof(System.Runtime.CompilerServices.ExtensionAttribute), false)) continue;
                            foreach (var mi in t.GetMethods(BindingFlags.Public | BindingFlags.Static))
                            {
                                if (!mi.IsDefined(typeof(System.Runtime.CompilerServices.ExtensionAttribute), false)) continue;
                                var key = (t.Namespace ?? "") + "|" + mi.Name;
                                if (!_extIndex.TryGetValue(key, out var list)) _extIndex[key] = list = new List<MethodInfo>();
                                list.Add(mi);
                            }
                        }
                    }
                }
                var r = new List<MethodInfo>();
                foreach (var ns in _usings)
                    if (_extIndex.TryGetValue(ns + "|" + name, out var l)) r.AddRange(l);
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
                if (ra.Mod != (p.IsOut ? "out" : p.IsIn ? "in" : "ref")) return -1;
                if (ra.Operand == null)
                {
                    if (ra.DeclVar) return 3;
                    var dt = ra.DeclType ?? ResolveType(ra.DeclTypeName!);
                    return dt == et ? 3 : -1;
                }
                return Bind(ra.Operand) == et ? 3 : -1;
            }
            if (arg is RefArgExpr) return -1;
            if (arg is LambdaExpr lam) return LambdaFits(lam, param) ? 2 : -1;
            return ArgScore(arg, param);
        }

        int ArgScore(Expr arg, Type param)
        {
            var at = Bind(arg);
            if (at == param) return 3;
            if (ImplicitlyConvertible(at, param)) return 1;
            return -1;
        }

        T? PickOverload<T>(IEnumerable<T> candidates, List<Expr> args) where T : MethodBase
        {
            T? best = null;
            int bestScore = -1;
            foreach (var c in candidates)
            {
                if (c.IsGenericMethodDefinition) continue;
                var ps = c.GetParameters();
                if (ps.Length != args.Count) continue;
                int score = 0;
                foreach (var (p, a) in ps.Zip(args, (p, a) => (p, a)))
                {
                    if (p.ParameterType.IsPointer || (!p.ParameterType.IsByRef && !IsSupported(p.ParameterType))) { score = -1; break; }
                    int s = ArgScore(a, p);
                    if (s < 0) { score = -1; break; }
                    score += s;
                }
                if (score > bestScore) { best = c; bestScore = score; }
            }
            return best;
        }

        Type BindCall(CallExpr c)
        {
            if (!(c.Callee is MemberExpr callee) || Bind(callee) != TMethodGroup)
            {
                // invoking a delegate value: d(args) == d.Invoke(args)
                var dt = Bind(c.Callee);
                if (!typeof(Delegate).IsAssignableFrom(dt) || dt == typeof(Delegate) || dt == typeof(MulticastDelegate))
                    throw new SlimCsException("only methods and delegates can be called", c.Pos);
                var inv = dt.GetMethod("Invoke")!;
                if (PickOverload(new[] { inv }, c.Args) == null) throw new SlimCsException("the arguments do not match the delegate", c.Pos);
                if (inv.ReturnType != TVoid && !IsSupported(inv.ReturnType)) throw new SlimCsException($"return type '{inv.ReturnType}' is not supported", c.Pos);
                FinalizeRefArgs(inv, c.Args);
                c.Method = inv;
                c.Receiver = c.Callee;
                return c.Type = inv.ReturnType;
            }
            var g = callee.M!;
            var flags = BindingFlags.Public | (g.IsStatic ? BindingFlags.Static : BindingFlags.Instance);
            Type[]? explicitArgs = null;
            if (callee.TypeArgs != null)
            {
                explicitArgs = new Type[callee.TypeArgs.Count];
                for (int i = 0; i < explicitArgs.Length; i++) explicitArgs[i] = ResolveTypeOrThrow(callee.TypeArgs[i], c.Pos);
            }
            MethodInfo? method = null;
            if (g.Extensions == null)
                method = PickOverload(Expand(g.DeclaringType!.GetMethods(flags).Where(x => x.Name == callee.Name), explicitArgs, c.Args), c.Args);
            bool viaExtension = false;
            if (method == null && !g.IsStatic)
            {
                // receiver.M(args) == Ext.M(receiver, args) when no instance method fits
                var exts = g.Extensions ?? FindExtensions(callee.Name);
                var args2 = new List<Expr>(c.Args.Count + 1) { callee.Target };
                args2.AddRange(c.Args);
                method = PickOverload(Expand(exts, explicitArgs, args2), args2);
                if (method != null) { c.Args.Insert(0, callee.Target); viaExtension = true; }
            }
            if (method == null) throw new SlimCsException($"no overload of '{callee.Name}' matches the arguments", c.Pos);
            if (method.ReturnType != TVoid && !IsSupported(method.ReturnType))
                throw new SlimCsException($"return type '{method.ReturnType}' is not supported", c.Pos);
            FinalizeRefArgs(method, c.Args);
            c.Method = method;
            c.Receiver = g.IsStatic || viaExtension ? null : callee.Target;
            return c.Type = method.ReturnType;
        }

        /// <summary>
        /// Type arguments of a generic method from its (non-lambda) arguments: T, T[], and constructed types
        /// (List&lt;T&gt;, IEnumerable&lt;T&gt; matched against the argument's type, base types and interfaces).
        /// </summary>
        Type[]? InferTypeArgs(MethodInfo m, List<Expr> args)
        {
            var ps = m.GetParameters();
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
                if (at == TNull || IsMarker(at) || at == TVoid) continue;
                if (!Unify(pt, at, map)) return null;
            }
            // lambdas: once a delegate parameter's argument types are known, bind a copy of the body to get its result
            // type (e.g. Select(l, x => x.ToString()) gives TResult = string). Repeat while that makes progress.
            for (bool progress = true; progress;)
            {
                progress = false;
                for (int i = 0; i < ps.Length; i++)
                {
                    if (!(args[i] is LambdaExpr lam) || lam.Body == null) continue;
                    var pt = ps[i].ParameterType;
                    if (!pt.IsGenericType || !typeof(Delegate).IsAssignableFrom(pt.GetGenericTypeDefinition())) continue;
                    var inv = pt.GetGenericTypeDefinition().GetMethod("Invoke")!;
                    var defArgs = pt.GetGenericTypeDefinition().GetGenericArguments();
                    var useArgs = pt.GetGenericArguments();
                    var dmap = new Dictionary<Type, Type>();
                    for (int k = 0; k < defArgs.Length; k++) dmap[defArgs[k]] = useArgs[k]; // Func<T, TResult> -> Func<TSource, TResult'>
                    var ips = inv.GetParameters();
                    if (ips.Length != lam.Params.Count) return null;
                    var known = new Type[ips.Length];
                    bool ok = true;
                    for (int k = 0; k < ips.Length && ok; k++) ok = (known[k] = Subst(Subst(ips[k].ParameterType, dmap)!, map)!) != null && !known[k].ContainsGenericParameters;
                    if (!ok) continue;
                    var retT = Subst(inv.ReturnType, dmap)!;
                    if (!retT.ContainsGenericParameters || Subst(retT, map) is Type done && !done.ContainsGenericParameters) continue;
                    var bt = BindLambdaBodyCopy(lam, known);
                    if (bt == null || bt == TVoid) continue;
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
                for (int i = 0; i < paramTypes.Length; i++) Declare(copy.Params[i].Name, paramTypes[i], copy.Params[i].Pos);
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
        }

        Type BindNew(NewExpr n)
        {
            var t = ResolveTypeOrThrow(n.TypeName, n.Pos);
            if (IsStruct(t) && n.Args.Count == 0) return n.Type = t; // zero-init
            n.Ctor = PickOverload(t.GetConstructors(), n.Args)
                ?? throw new SlimCsException($"no constructor of '{t.Name}' matches the arguments", n.Pos);
            FinalizeRefArgs(n.Ctor, n.Args);
            return n.Type = t;
        }

        /// <summary>Declares `out var` locals and checks that ref/out/in operands are variables.</summary>
        void FinalizeRefArgs(MethodBase m, List<Expr> args)
        {
            var ps = m.GetParameters();
            for (int i = 0; i < args.Count; i++)
            {
                if (args[i] is LambdaExpr lam) { lam.DelegateType = ps[i].ParameterType; continue; }
                if (!(args[i] is RefArgExpr ra) || ra.Finalized) continue;
                ra.Finalized = true;
                var et = ps[i].ParameterType.GetElementType()!;
                if (ra.Operand == null)
                {
                    // locals live below the temps: a declaration after temps were taken would overlap them
                    if (_val != _localVal || _ref != _localRef) throw new SlimCsException("'out' variable declaration is not supported here; declare the variable first", ra.Pos);
                    Declare(ra.DeclName!, et, ra.Pos);
                    ra.Operand = new NameExpr { Pos = ra.Pos, Name = ra.DeclName! };
                }
                Bind(ra.Operand);
                bool ok = ra.Operand is NameExpr { Local: { } } || ra.Operand is IndexExpr { Elem: { } } || TryPlace(ra.Operand, out _);
                if (!ok) throw new SlimCsException($"a '{ra.Mod}' argument must be a variable, an array element or a field of a struct variable", ra.Pos);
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
            var cands = new List<MethodInfo>();
            foreach (var t in new[] { lt, rt }.Distinct())
                if (!t.IsPrimitive && t != TString && t != TNull && !IsMarker(t))
                    cands.AddRange(t.GetMethods(BindingFlags.Public | BindingFlags.Static).Where(m => m.Name == name));
            return cands.Count == 0 ? null : PickOverload(cands, new List<Expr> { l, r });
        }

        // ---------------- places (addressable value-type storage in the frame) ----------------

        /// <summary>Address of a value-type local or a field of one (no copy).</summary>
        bool TryPlace(Expr e, out int addr)
        {
            Bind(e);
            if (e is NameExpr n && n.Local != null && !IsRef(n.Local.Type)) { addr = n.Local.Slot; return true; }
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
                case MemberKind.StructField:
                    if (dst < 0) return;
                    if (IsNarrowField(mm)) Emit(m.Type == TBool ? Op.LdU8 : Op.LdU16, dst, StructAddr(m.Target) + mm.Offset);
                    else EmitMove(dst, StructAddr(m.Target) + mm.Offset, m.Type!);
                    return;
                case MemberKind.Field:
                    EmitMemberAccess(SiteKind.FieldGet, mm.Field!, null, mm.IsStatic ? null : m.Target, null, dst < 0 ? Temp(m.Type!) : dst, m.Type!);
                    return;
                case MemberKind.Property:
                    var getter = mm.Property!.GetGetMethod() ?? throw new SlimCsException($"property '{m.Name}' has no getter", m.Pos);
                    EmitCall(getter, mm.IsStatic ? null : m.Target, Array.Empty<Expr>(), dst < 0 ? Temp(m.Type!) : dst);
                    return;
            }
            throw new SlimCsException($"'{m.Name}' is not a value", m.Pos);
        }

        static object ConstOf(object? v, Type t)
        {
            if (t.IsEnum) return Convert.ToInt64(v) is var l && (Type.GetTypeCode(t) == TypeCode.Int64 || Type.GetTypeCode(t) == TypeCode.UInt64) ? (object)l : (int)l;
            return v!;
        }

        /// <summary>Stores the value of `value` (already of the member's type) into a non-local target.</summary>
        void StoreToMember(MemberExpr m, int src)
        {
            var mm = m.M!;
            switch (mm.Kind)
            {
                case MemberKind.StructField:
                    if (!TryPlace(m.Target, out var a))
                        throw new SlimCsException($"cannot modify '{m.Name}': the containing struct is not a variable", m.Pos);
                    if (IsNarrowField(mm)) Emit(m.Type == TBool ? Op.StU8 : Op.StU16, a + mm.Offset, src);
                    else EmitMove(a + mm.Offset, src, m.Type!);
                    return;
                case MemberKind.Field:
                    EmitMemberAccess(SiteKind.FieldSet, mm.Field!, src, mm.IsStatic ? null : m.Target, null, -1, null);
                    return;
                case MemberKind.Property:
                    var setter = mm.Property!.GetSetMethod() ?? throw new SlimCsException($"property '{m.Name}' is read-only", m.Pos);
                    EmitCallRaw(setter, mm.IsStatic ? null : m.Target, new[] { src }, -1);
                    return;
            }
            throw new SlimCsException($"cannot assign to '{m.Name}'", m.Pos);
        }

        void EmitCall(MethodBase method, Expr? receiver, IList<Expr> args, int dst)
        {
            var ps = method.GetParameters();
            var argOps = new int[args.Count];
            List<(IndexExpr Ix, int Arr, int Idx, int Tmp)>? writeBack = null;
            for (int i = 0; i < args.Count; i++)
            {
                var pt = ps[i].ParameterType;
                if (!pt.IsByRef) { argOps[i] = AnyAs(args[i], pt); continue; }
                var et = pt.GetElementType()!;
                if (args[i] is RefArgExpr { Operand: IndexExpr { Elem: { } } ix } ra)
                {
                    // array element: copy in, pass the copy by reference, copy back after the call
                    var (arr, idx) = ArrIdx(ix);
                    int tmp = Temp(et);
                    var ops = ElemOps(et);
                    if (ra.Mod != "out") EmitElem(ops.Ld, tmp, arr, idx, et);
                    if (ra.Mod != "in") (writeBack ??= new List<(IndexExpr, int, int, int)>()).Add((ix, arr, idx, tmp));
                    argOps[i] = tmp;
                }
                else argOps[i] = RefOperand(args[i], et);
            }
            EmitCallRaw(method, receiver, argOps, dst);
            if (writeBack != null)
                foreach (var (ix, arr, idx, tmp) in writeBack) EmitElem(ElemOps(ix.Type!).St, arr, idx, tmp, ix.Type!);
        }

        void EmitCallRaw(MethodBase method, Expr? receiver, int[] argOps, int dst)
        {
            var ret = method is MethodInfo mi ? mi.ReturnType : method is ConstructorInfo ci ? ci.DeclaringType! : TVoid;
            bool hasRet = ret != TVoid;
            if (hasRet && dst < 0) dst = Temp(ret);
            var ops = new List<int>();
            if (hasRet) ops.Add(dst);
            Type? recvType = null;
            if (receiver != null && !(method is ConstructorInfo))
            {
                recvType = Bind(receiver);
                ops.Add(IsStruct(recvType) ? StructAddr(receiver) : Any(receiver));
                recvType = method.DeclaringType!.IsValueType ? recvType : method.DeclaringType;
            }
            ops.AddRange(argOps);
            if (SlimBindings.UseGeneratedWrappers && SlimBindings.Wrappers.TryGetValue(method, out var fn))
            {
                long p = (long)fn;
                _code.Add(Op.CallW); _code.Add((int)p); _code.Add((int)(p >> 32)); _code.Add(ops.Count);
            }
            else if (SlimBindings.UseIl2CppMethodPointers && PtrInvokers.Get(method) is Invoker pinv)
            {
                // reference-type args/results travel as raw object pointers in value slots
                bool isCtor = method is ConstructorInfo;
                int k = hasRet ? 1 : 0;
                if (recvType != null)
                {
                    if (!recvType.IsValueType) { int t = Temp(TLong); Emit(Op.RefToPtr, t, ops[k]); ops[k] = t; }
                    k++;
                }
                var ps = method.GetParameters();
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
                _code.Add(Op.CallD); _code.Add(PoolIndex(pinv)); _code.Add(ops.Count);
                _code.AddRange(ops);
                _lastInc = _lastMov = -1;
                if (refDst >= 0) Emit(Op.PtrToRef, refDst, ops[0]);
                return;
            }
            else if (SlimBindings.UseDelegateInvokers && method is MethodInfo dm && DelegateInvokers.Get(dm) is Invoker inv)
            {
                _code.Add(Op.CallD); _code.Add(PoolIndex(inv)); _code.Add(ops.Count);
            }
            else
            {
                var site = new CallSite
                {
                    Kind = method is ConstructorInfo ? SiteKind.Ctor : SiteKind.Method,
                    Method = method,
                    ResultType = hasRet ? ret : null,
                    ReceiverType = recvType,
                    ArgTypes = method.GetParameters().Select(x => x.ParameterType).ToArray(),
                };
                _code.Add(Op.CallR); _code.Add(PoolIndex(site)); _code.Add(ops.Count);
            }
            _code.AddRange(ops);
            _lastInc = _lastMov = -1;
        }

        void EmitMemberAccess(SiteKind kind, FieldInfo field, int? valueOp, Expr? receiver, object? _, int dst, Type? resultType)
        {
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

        void IntoNew(NewExpr n, int dst)
        {
            if (dst < 0) dst = Temp(n.Type!);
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
                else { src = Temp(tt); EmitConvert(src, tmp, bt, tt); }
            }
            StoreToMember(target, src);
            if (dst >= 0) EmitMove(dst, src, tt);
        }
    }
}
