using System;
using System.Collections.Generic;
using System.Reflection;

namespace SlimCs
{
    /// <summary>
    /// Copies of script struct values that nobody can tell from sharing the box: a variable / parameter that is never
    /// changed in place keeps the box it was given. "In place" means a field store (x.f = v, x.f++), an indexer store
    /// through a mutating set_Item, a call of a method that changes `this`, or passing x by ref / out. Giving x a new
    /// value (x = v, x++ through operator ++) replaces the box and changes no other variable's value.
    /// The check goes by name over the whole function (any variable of that name).
    /// </summary>
    internal sealed partial class Compiler
    {
        static readonly Dictionary<Type, FieldInfo[]> NodeFields = new Dictionary<Type, FieldInfo[]>();

        /// <summary>Every direct child expression / statement of a node.</summary>
        static IEnumerable<object> Children(object n)
        {
            FieldInfo[] fs;
            lock (NodeFields)
                if (!NodeFields.TryGetValue(n.GetType(), out fs!))
                {
                    var l = new List<FieldInfo>();
                    foreach (var f in n.GetType().GetFields(BindingFlags.Public | BindingFlags.Instance))
                        if (typeof(Expr).IsAssignableFrom(f.FieldType) || typeof(Stmt).IsAssignableFrom(f.FieldType)
                            || f.FieldType == typeof(List<Expr>) || f.FieldType == typeof(List<Stmt>) || f.FieldType == typeof(List<Expr>)
                            || f.FieldType.IsGenericType && f.FieldType.GetGenericTypeDefinition() == typeof(List<>))
                            l.Add(f);
                    NodeFields[n.GetType()] = fs = l.ToArray();
                }
            foreach (var f in fs)
            {
                var v = f.GetValue(n);
                if (v is Expr || v is Stmt) yield return v;
                else if (v is System.Collections.IList list)
                    foreach (var x in list)
                    {
                        if (x is Expr || x is Stmt) yield return x;
                        else if (x is System.Runtime.CompilerServices.ITuple t)
                            for (int i = 0; i < t.Length; i++) if (t[i] is Expr || t[i] is Stmt) yield return t[i]!;
                    }
            }
        }

        /// <summary>The variable a place starts from: x of x, x.f.g, x[i] (null: not a variable's).</summary>
        static string? Root(Expr e) => e switch
        {
            NameExpr n => n.Name,
            MemberExpr m => Root(m.Target),
            IndexExpr x => Root(x.Target),
            CastExpr c => Root(c.Operand),
            _ => null,
        };

        /// <summary>The root of a place changed in place by e itself (not counting x = v), or null.</summary>
        static string? InPlaceRoot(object n, HashSet<string> mutating)
        {
            switch (n)
            {
                case AssignExpr a when a.Target is MemberExpr tm: return Root(tm.Target);
                case AssignExpr a when a.Target is IndexExpr ti && ti.Target is NameExpr tn && mutating.Contains("set_Item"): return tn.Name;
                case AssignExpr a when a.Target is IndexExpr ti && ti.Target is MemberExpr: return Root(ti.Target); // x.f[i] = v: x.f may be a struct (by name: unknown)
                case UnaryExpr { Op: "++" or "--", Operand: MemberExpr um }: return Root(um.Target);
                case CallExpr c when c.Callee is MemberExpr cm && mutating.Contains(cm.Name): return Root(cm.Target);
                case RefArgExpr r when r.Operand != null: return Root(r.Operand);
                default: return null;
            }
        }

        static void Walk(object n, Action<object> f)
        {
            f(n);
            foreach (var c in Children(n)) Walk(c, f);
        }

        /// <summary>
        /// One walk of a body: the roots it changes in place for sure, and per method name the roots it calls that
        /// method on / stores through an indexer of (in place when the method changes `this`).
        /// </summary>
        sealed class InPlaceInfo
        {
            public readonly HashSet<string> Sure = new HashSet<string>();
            public readonly List<(string Method, string Root)> IfMutating = new List<(string, string)>();
        }
        static readonly System.Runtime.CompilerServices.ConditionalWeakTable<object, InPlaceInfo> InPlaceCache = new System.Runtime.CompilerServices.ConditionalWeakTable<object, InPlaceInfo>();

        static InPlaceInfo Info(object body)
        {
            if (InPlaceCache.TryGetValue(body, out var info)) return info;
            info = new InPlaceInfo();
            var i = info;
            Walk(body, x =>
            {
                switch (x)
                {
                    case AssignExpr a when a.Target is IndexExpr ti && ti.Target is NameExpr tn: i.IfMutating.Add(("set_Item", tn.Name)); break;
                    case CallExpr c when c.Callee is MemberExpr cm && Root(cm.Target) is string cr: i.IfMutating.Add((cm.Name, cr)); break;
                    case RefArgExpr { DeclName: string d }: i.Sure.Add(d); break;
                    default: if (InPlaceRoot(x, Empty) is string s) i.Sure.Add(s); break;
                }
            });
            InPlaceCache.AddOrUpdate(body, info);
            return info;
        }
        static readonly HashSet<string> Empty = new HashSet<string>();

        /// <summary>The names changed in place anywhere in body (nested lambdas / local functions too).</summary>
        static HashSet<string> InPlaceNames(object? body, HashSet<string> mutating)
        {
            var r = new HashSet<string>();
            if (body == null) return r;
            var info = Info(body);
            r.UnionWith(info.Sure);
            foreach (var (m, root) in info.IfMutating) if (mutating.Contains(m)) r.Add(root);
            return r;
        }

        /// <summary>Methods (by name) of the script classes that change `this` in place, to a fixed point (they may call each other).</summary>
        static HashSet<string> MutatingMethods(List<Stmt> stmts)
        {
            var methods = new List<(string Name, LambdaExpr Lam)>();
            foreach (var s in stmts)
                if (s is ClassDeclStmt cd)
                    foreach (var (mn, f) in cd.Methods) if (mn != ".ctor") methods.Add((mn, f.Lambda));
            var set = new HashSet<string>();
            for (bool more = true; more;)
            {
                more = false;
                foreach (var (mn, lam) in methods)
                    if (!set.Contains(mn) && InPlaceNames((object?)lam.Block ?? lam.Body, set).Contains("this")) { set.Add(mn); more = true; }
            }
            return set;
        }

        /// <summary>
        /// recv.M(...) where M is virtual in the receiver's static class st (or a base): per class this compile knows that
        /// derives from st, the nearest declaration of M; the classes whose one is not owner's get a branch.
        /// </summary>
        void VirtualCall(CallExpr c, ScriptType st, ScriptType owner, string m)
        {
            bool isVirtual = false;
            for (var t = st; t != null; t = t.Base) if (t.Virtuals.Contains(m)) { isVirtual = true; break; }
            if (!isVirtual) return;
            var branches = new List<(ScriptType, CallExpr)>();
            var known = new List<ScriptType>();
            var impls = new Dictionary<ScriptType, List<ScriptType>>();
            foreach (var k in _classList)
            {
                bool derived = false;
                for (var t = k; t != null; t = t.Base) if (ReferenceEquals(t, st)) { derived = true; break; }
                if (!derived) continue;
                var impl = k.MethodOwner(m)!;
                if (ReferenceEquals(impl, owner)) { known.Add(k); continue; }
                if (!impls.TryGetValue(impl, out var ks)) impls[impl] = ks = new List<ScriptType>();
                ks.Add(k);
            }
            if (impls.Count == 0) return; // nothing overrides it here
            c.Recv = new HoleExpr { Pos = c.Pos, Type = c.Args[0].Type ?? Bind(c.Args[0]) };
            foreach (var (impl, ks) in impls)
                foreach (var k in ks)
                {
                    var bc = new CallExpr { Pos = c.Pos, HasThis = true, Callee = new NameExpr { Pos = c.Pos, Name = impl.Name + "." + m } };
                    bc.Args.Add(new HoleExpr { Pos = c.Pos, Type = k.StaticType });
                    for (int i = 1; i < c.Args.Count; i++) bc.Args.Add(c.Args[i]);
                    branches.Add((k, bc));
                }
            // a class another compile declared: its method table (a delegate of the declared method's type)
            var fb = new CallExpr { Pos = c.Pos, Callee = new CastExpr { Pos = c.Pos, To = _locals[owner.Name + "." + m].Type, Operand = new CallExpr { Pos = c.Pos,
                Callee = new MemberExpr { Pos = c.Pos, Target = new NameExpr { Pos = c.Pos, Name = "SlimCs.ScriptType" }, Name = "VirtualOf" },
                Args = { c.Recv, new LitExpr { Pos = c.Pos, Value = m, Type = typeof(string) } } } } };
            fb.Args.Add(c.Recv);
            for (int i = 1; i < c.Args.Count; i++) fb.Args.Add(c.Args[i]);
            c.Branches = branches; c.Known = known; c.Fallback = fb;
        }

        /// <summary>A virtual call: the receiver once, then the class tests and one call per branch.</summary>
        void EmitVirtualCall(CallExpr call, int dst)
        {
            var t = call.Type!;
            if (t != TVoid && dst < 0) dst = Temp(t);
            int recv = Any(call.Args[0]);
            call.Recv!.Slot = recv;
            var end = new Label();
            var labels = new List<Label>();
            foreach (var (k, bc) in call.Branches!)
            {
                var l = new Label(); labels.Add(l);
                ((HoleExpr)bc.Args[0]).Slot = recv;
                EmitJump(Op.JTypeEq, l, recv, PoolIndex(k));
            }
            var direct = new Label();
            foreach (var k in call.Known!) EmitJump(Op.JTypeEq, direct, recv, PoolIndex(k));
            Into(call.Fallback!, t == TVoid ? -1 : dst);
            EmitJump(Op.Jmp, end);
            Mark(direct);
            var branches = call.Branches; call.Branches = null; // the declared method: the call itself, receiver in the slot
            var saved = call.Args[0];
            call.Args[0] = new HoleExpr { Pos = call.Pos, Type = call.Recv.Type, Slot = recv };
            Into(call, t == TVoid ? -1 : dst);
            call.Args[0] = saved; call.Branches = branches;
            EmitJump(Op.Jmp, end);
            for (int i = 0; i < branches.Count; i++)
            {
                Mark(labels[i]);
                Into(branches[i].Call, t == TVoid ? -1 : dst);
                EmitJump(Op.Jmp, end);
            }
            Mark(end);
        }

        HashSet<string> _mutating = new HashSet<string>();    // the script's methods that change `this`
        HashSet<string> _inPlace = new HashSet<string>();     // names changed in place in the function being compiled
    }
}
