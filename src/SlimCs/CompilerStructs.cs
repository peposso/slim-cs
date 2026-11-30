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

        // Walk: AstWalk.g.cs (generated from the AST types by tests/SlimCs.Tests/AstWalkTests.cs)

        /// <summary>
        /// One walk of a body: the roots it changes in place for sure, and per method name the roots it calls that
        /// method on / stores through an indexer of (in place when the method changes `this`).
        /// </summary>
        sealed class InPlaceInfo
        {
            // made on the first name (most bodies leave most of them empty); the empty ones read as Empty, never written
            HashSet<string>? _sure, _captured, _recyclable, _byRef;
            List<(string Method, string Root)>? _ifMutating;
            public HashSet<string> Sure => _sure ?? Empty;
            public List<(string Method, string Root)> IfMutating => _ifMutating ?? NoCalls;
            public HashSet<string> Captured => _captured ?? Empty;   // names read / written inside a nested lambda / local function (no box recycling)
            public HashSet<string> Recyclable => _recyclable ?? Empty; // x = (a new box), T x = (a new box), x op= v
            public HashSet<string> ByRef => _byRef ?? Empty;         // passed by ref / out
            public void AddSure(string n) => (_sure ??= new HashSet<string>()).Add(n);
            public void AddRecyclable(string n) { AddSure(n); (_recyclable ??= new HashSet<string>()).Add(n); }
            public void AddByRef(string n) => (_byRef ??= new HashSet<string>()).Add(n);
            public void AddCall(string method, string root) => (_ifMutating ??= new List<(string, string)>()).Add((method, root));
            public HashSet<string> CapturedSet() => _captured ??= new HashSet<string>();
        }
        static readonly List<(string Method, string Root)> NoCalls = new List<(string, string)>();

        /// <summary>A value that makes a new struct box (a recycled box may hold it: Compiler.Recycle).</summary>
        static bool MakesBox(Expr? e) => e is NewExpr || e is CallExpr || e is BinaryExpr || e is StructCopyExpr { New: { } } || e is TypeExpr { Default: true } || e is LitExpr { Value: null };
        static readonly System.Runtime.CompilerServices.ConditionalWeakTable<object, InPlaceInfo> InPlaceCache = new System.Runtime.CompilerServices.ConditionalWeakTable<object, InPlaceInfo>();

        static InPlaceInfo Info(object body)
        {
            InPlaceInfo? info;
            if (body is Stmt bs) { if (bs.InPlace is InPlaceInfo si) return si; }
            else if (InPlaceCache.TryGetValue(body, out info)) return info;
            info = new InPlaceInfo();
            var i = info;
            Walk(body, x =>
            {
                switch (x)
                {
                    case AssignExpr a when a.Target is IndexExpr ti && ti.Target is NameExpr tn: i.AddCall("set_Item", tn.Name); break;
                    case CallExpr c when c.Callee is MemberExpr cm && Root(cm.Target) is string cr: i.AddCall(cm.Name, cr); break;
                    case RefArgExpr { DeclName: string d }: i.AddSure(d); i.AddByRef(d); break;
                    // x = new T(..) / F(..) / a + b, x op= v, T x = new ..: x's box is overwritten in place (a recycled box), so it is x's own
                    case AssignExpr { Target: NameExpr rn } ra when ra.Op != "=" || MakesBox(ra.Value): i.AddRecyclable(rn.Name); break;
                    // x++ / --x: x = op_Increment(x) for a script struct (Bind makes the assignment later)
                    case UnaryExpr { Op: "++" or "--", Operand: NameExpr un }: i.AddRecyclable(un.Name); break;
                    case DeclStmt ds: foreach (var v in ds.Vars) if (MakesBox(v.Init)) i.AddRecyclable(v.Name); break;
                    case LambdaExpr: case FuncDeclStmt: Names(x, i.CapturedSet()); break;
                    default:
                        if (InPlaceRoot(x, Empty) is string s) i.AddSure(s);
                        if (x is RefArgExpr { Operand: NameExpr rr }) i.AddByRef(rr.Name);
                        break;
                }
            });
            if (body is Stmt st) st.InPlace = info;
            else InPlaceCache.AddOrUpdate(body, info);
            return info;
        }
        static readonly HashSet<string> Empty = new HashSet<string>();

        static void Names(object n, HashSet<string> into) => Walk(n, y => { if (y is NameExpr ne) into.Add(ne.Name); });

        /// <summary>Recycle's slots for the names of a body (the fixed variable slot unless a parameter, the reusable box's).</summary>
        Dictionary<string, (int X, int Sr)> RecycleSlots(InPlaceInfo ri, HashSet<string> captured, ICollection<string> paramNames)
        {
            var slots = new Dictionary<string, (int X, int Sr)>();
            foreach (var nm in ri.Recyclable)
                if (!ri.ByRef.Contains(nm) && !captured.Contains(nm))
                {
                    slots[nm] = (paramNames.Contains(nm) ? -1 : _localRef++, _localRef++);
                    if (_localRef > _maxRef) _maxRef = _localRef;
                }
            _ref = Math.Max(_ref, _localRef); _outerMaxRef = Math.Max(_outerMaxRef, _localRef);
            return slots;
        }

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
            if (st.IsInterface || owner.IsInterface) isVirtual = true; // (a member of an interface it extends)
            if (!isVirtual) return;
            var branches = new List<(ScriptType, CallExpr)>();
            var known = new List<ScriptType>();
            var impls = new Dictionary<ScriptType, List<ScriptType>>();
            foreach (var k in _classList)
            {
                if (k.IsInterface || !k.Is(st)) continue;
                var impl = k.MethodOwner(m);
                if (impl == null) continue; // (an abstract class that leaves it to the classes derived from it)
                if (!ReferenceEquals(impl, owner) && !TakesArgs(impl.Name + "." + m, c.Args.Count)) continue; // another overload's override (M(a, b) beside abstract M(a, b, c))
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
            bool byRef = false;
            for (int i = 1; i < c.Args.Count; i++) if (c.Args[i] is RefArgExpr { Mod: not "in" } || c.Args[i] is SpanExpr) byRef = true; // (a span: three arguments, ExpandSpanArgs)
            if (byRef)
            {
                // out / ref arguments: the cells are made per call (ExpandRefArgs), which a delegate call cannot do; a class another
                // compile declared runs the declared method
                var dn = owner.Name + "." + m;
                if (_overloads.TryGetValue(dn, out var dovs)) dn = PickScriptOverload(dovs, c.Args, c.Pos);
                var dc = new CallExpr { Pos = c.Pos, HasThis = true, Callee = new NameExpr { Pos = c.Pos, Name = dn } };
                dc.Args.Add(c.Recv);
                for (int i = 1; i < c.Args.Count; i++) dc.Args.Add(c.Args[i]);
                c.Branches = branches; c.Known = known; c.Fallback = dc;
                return;
            }
            // a class another compile declared: its method table (a delegate of the declared method's type)
            var declared = owner.Name + "." + m;
            if (_overloads.TryGetValue(declared, out var ovs)) declared = PickScriptOverload(ovs, c.Args, c.Pos); // (the one these arguments take)
            var fb = new CallExpr { Pos = c.Pos, Callee = new CastExpr { Pos = c.Pos, To = _locals[declared].Type, Operand = new CallExpr { Pos = c.Pos,
                Callee = new MemberExpr { Pos = c.Pos, Target = new NameExpr { Pos = c.Pos, Name = "SlimCs.ScriptType" }, Name = "VirtualOf" },
                Args = { c.Recv, new LitExpr { Pos = c.Pos, Value = m, Type = typeof(string) } } } } };
            fb.Args.Add(c.Recv);
            for (int i = 1; i < c.Args.Count; i++) fb.Args.Add(c.Args[i]);
            c.Branches = branches; c.Known = known; c.Fallback = fb;
        }

        /// <summary>The script function (or one of its overloads) has n parameters (`this` included).</summary>
        bool TakesArgs(string name, int n)
        {
            if (_overloads.TryGetValue(name, out var ovs)) { foreach (var o in ovs) if (TakesArgs1(o, n)) return true; return false; }
            return TakesArgs1(name, n);
        }

        bool TakesArgs1(string name, int n)
        {
            if (!_locals.TryGetValue(name, out var l) || l.Func == null) return false;
            int k = 0;
            foreach (var _ in Params(l.Type.GetMethod("Invoke")!)) k++;
            if (l.Func.SpanAt != null) foreach (var sp in l.Func.SpanAt) if (sp) k -= 2;
            if (l.Func.ElemAt != null) foreach (var ep in l.Func.ElemAt) if (ep) k -= 1;
            return k == n || l.Func.Defaults != null && n < k;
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
        bool _noRecycle = true;                               // the function being compiled has lambdas (Recycle is off)
        int _recycle = -1;                                    // the slot of a box the struct being made may reuse (RenewS), -1: none, -2: the function's return box (sret, Fix 4)
        // per name that Recycle may serve: the variable's own slot (-1: a parameter's) and the reusable box's, both for the whole function
        Dictionary<string, (int X, int Sr)>? _recycleSlots;
        HashSet<Local>? _recycleParams;

        /// <summary>
        /// x = (a value making a new struct box) for a local x that owns its box: the value is made in the box of a hidden
        /// per-site local, then x and that local swap boxes (x's old box is the next one to reuse). Both boxes are held by
        /// nothing else: x is in _inPlace (never shares a box) and the hidden local only by this site; RenewS checks the type.
        /// </summary>
        bool Recycle(Local x, Expr value, int pos, Type t)
        {
            if (!CanRecycle(x, value, out int sr)) return false;
            int tmp = Temp(x.Type);
            int saved = _recycle;
            _recycle = sr;
            try { IntoAs(value, tmp, t); } // (value and t as parameters, not a closure: nothing allocated when it does not recycle)
            finally { _recycle = saved; }
            RecycleSwap(x, sr, tmp);
            return true;
        }

        /// <summary>Recycle's conditions; sr: the reusable box's slot.</summary>
        bool CanRecycle(Local x, Expr value, out int sr)
        {
            sr = 0;
            if (_noRecycle || _recycleSlots == null || !_recycleSlots.TryGetValue(x.Name, out var rs) || !(x.Fixed || _recycleParams!.Contains(x))
                || !IsScriptStruct(x.Type) || !_inPlace.Contains(x.Name) || x.LamDepth != _lamDepth || x.ReadOnly || !MakesBox(value)) return false;
            sr = rs.Sr;
            return true;
        }

        /// <summary>x's old box becomes the reusable one, the value made in tmp becomes x's.</summary>
        void RecycleSwap(Local x, int sr, int tmp)
        {
            EmitMove(sr, x.Slot, x.Type);
            EmitMove(x.Slot, tmp, x.Type);
        }

        /// <summary>The struct being made takes the reusable box, if there is one (once: nested values make their own).</summary>
        void EmitNewStruct(int dst, ScriptType cls)
        {
            if (_recycle == -2 && cls.IsStruct) { _code.Add(Op.RenewS); _code.Add(dst); Fix(_curFn!, 4); _code.Add(PoolIndex(cls)); _lastInc = _lastMov = -1; _recycle = -1; }
            else if (_recycle >= 0 && cls.IsStruct) { Emit(Op.RenewS, dst, _recycle, PoolIndex(cls)); _recycle = -1; }
            else if (_recycle <= -10 && cls.IsStruct) { _code.Add(Op.RenewS); _code.Add(dst); _sitePatches.Add((_code.Count, -10 - _recycle)); _code.Add(0); _code.Add(PoolIndex(cls)); _lastInc = _lastMov = -1; _recycle = -1; }
            else Emit(Op.NewObj, dst, PoolIndex(cls));
        }
    }
}
