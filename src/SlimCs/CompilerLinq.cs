using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;

namespace SlimCs
{
    internal sealed partial class Compiler
    {
        /// <summary>
        /// LINQ written as a loop: `src.Where(p).Select(f).Sum()` and the like (Enumerable's eager operators after Where / Select
        /// with `x => e` lambdas) run as one foreach with the lambda bodies in place: no delegates, no calls back into the
        /// script per element (IL2CPP: 2-8x, docs/PERF_NOTES.md). Anything else (deferred results, other overloads, lambdas
        /// with blocks or nested lambdas, script types as elements) calls Enumerable as before.
        /// </summary>
        /// <summary>A LINQ chain written as a loop (TryLinqLoop): Where / Select stages, then the terminal call.</summary>
        sealed class LinqChain
        {
            public string Op = "";
            public MethodInfo Method = null!;
            public LambdaExpr? Terminal; public Expr? Seed;
            public List<(bool Where, LambdaExpr Lam, Type Out)> Stages = null!;
            public Expr Source = null!; public Type SourceType = null!, Elem = null!, TerminalIn = null!, Result = null!;
        }

        /// <summary>call as Where / Select stages and a terminal (Count, Any, All, First, Sum, Min, Max, Aggregate, ToList, ToArray)
        /// whose lambdas can be inlined, over plain element types; else null.</summary>
        LinqChain? MatchLinqChain(CallExpr call)
        {
            if (!(call.Method is MethodInfo tm) || tm.DeclaringType != typeof(Enumerable) || call.Before != null || call.Args.Count == 0) return null;
            string op = tm.Name;
            var tps = tm.GetParameters();
            // the terminal: its lambda (or seed, func) and what it takes
            LambdaExpr? tl = null; Expr? seed = null;
            switch (op)
            {
                case "Count": case "Any": case "First": case "FirstOrDefault": case "Sum": case "Min": case "Max":
                    if (call.Args.Count == 2) { if (!(call.Args[1] is LambdaExpr l1) || !Inlinable(l1, 1)) return null; tl = l1; }
                    else if (call.Args.Count != 1) return null;
                    break;
                case "All":
                    if (call.Args.Count != 2 || !(call.Args[1] is LambdaExpr l2) || !Inlinable(l2, 1)) return null;
                    tl = l2;
                    break;
                case "Aggregate":
                    if (call.Args.Count != 3 || !(call.Args[2] is LambdaExpr l3) || !Inlinable(l3, 2)) return null;
                    tl = l3; seed = call.Args[1];
                    break;
                case "ToList": case "ToArray":
                    if (call.Args.Count != 1) return null;
                    break;
                default: return null;
            }
            // the result: plain types only (Sum / Min / Max: int, long, float, double; not nullable / decimal)
            var rt = tm.ReturnType;
            if ((op == "Sum" || op == "Min" || op == "Max") && !(rt == TInt || rt == typeof(long) || (op == "Sum" && (rt == typeof(float) || rt == TDouble)))) return null;
            if ((op == "Min" || op == "Max") && tl == null && tps[0].ParameterType.GetGenericArguments()[0] != rt) return null; // Min(IEnumerable<int?>) ...
            // the Where / Select stages before it, innermost first
            var stages = new List<(bool Where, LambdaExpr Lam, Type Out)>();
            var src = call.Args[0];
            while (src is CallExpr sc && sc.Method is MethodInfo sm && sm.DeclaringType == typeof(Enumerable) && sc.Before == null
                   && (sm.Name == "Where" || sm.Name == "Select") && sc.Args.Count == 2 && sc.Args[1] is LambdaExpr sl && Inlinable(sl, 1)
                   && sm.GetParameters()[1].ParameterType.GetGenericArguments().Length == 2) // not the (x, index) overloads
            {
                stages.Insert(0, (sm.Name == "Where", sl, sm.ReturnType.GetGenericArguments()[0]));
                src = sc.Args[0];
            }
            if (tl == null && stages.Count == 0) return null; // nothing called back: Enumerable's own loop (Sum, Count of a collection) is as good
            var st = Bind(src);
            Type? et = ElemOf(st);
            if (et == null || !PlainElem(et)) return null;
            foreach (var s in stages) if (!PlainElem(s.Out)) return null;
            var tin = stages.Count > 0 ? stages[stages.Count - 1].Out : et; // what the terminal takes
            if (!PlainElem(rt) || op == "Aggregate" && !PlainElem(tm.GetGenericArguments()[1])) return null;
            return new LinqChain { Op = op, Method = tm, Terminal = tl, Seed = seed, Stages = stages, Source = src, SourceType = st, Elem = et, TerminalIn = tin, Result = rt };
        }

        bool TryLinqLoop(CallExpr call, int dst)
        {
            if (!(MatchLinqChain(call) is { } q)) return false;
            string op = q.Op; var tm = q.Method; var tl = q.Terminal; var seed = q.Seed; var stages = q.Stages; var src = q.Source;
            var st = q.SourceType; var et = q.Elem; var tin = q.TerminalIn; var rt = q.Result;

            int pos = call.Pos;
            NameExpr Nm(string n) => new NameExpr { Pos = pos, Name = n };
            LitExpr Lit(object v) => new LitExpr { Pos = pos, Value = v, Type = v.GetType() };
            Expr Not(Expr e) => new UnaryExpr { Pos = pos, Op = "!", Operand = e };
            Stmt Set(string n, Expr v) => new ExprStmt { Pos = pos, E = new AssignExpr { Pos = pos, Op = "=", Target = Nm(n), Value = v } };
            Stmt Inc(string n) => new ExprStmt { Pos = pos, E = new UnaryExpr { Pos = pos, Op = "++", Operand = Nm(n), Postfix = true } };
            Stmt If(Expr c, params Stmt[] then) { var b = new BlockStmt { Pos = pos }; b.Body.AddRange(then); return new IfStmt { Pos = pos, Cond = c, Then = b }; }
            Stmt Throw(string type, string msg) => new ThrowStmt { Pos = pos, Value = new NewExpr { Pos = pos, TypeName = type, Args = { Lit(msg) } } };
            Expr Call(Expr target, string name, params Expr[] args) { var c = new CallExpr { Pos = pos, Callee = new MemberExpr { Pos = pos, Target = target, Name = name } }; c.Args.AddRange(args); return c; }

            // the code: locals above the temps in use (like an inlined call, CompilerLambda.InlineBlockCall)
            var saved = (_localVal, _localRef, _val, _ref);
            _localVal = _val; _localRef = _ref;
            _envs.Add(null);
            int mark = PushScope();
            int id = _hidden++;
            string N(string what) => "$q" + what + id;
            var srcL = Declare(N("s"), st, pos);
            IntoAs(src, srcL.Slot, st);
            bool hasWhere = stages.Exists(s => s.Where);
            // the source's length when it has one (an array, a List<T> ...): ToArray / ToList size their result by it
            Expr? count = st.IsArray ? new MemberExpr { Pos = pos, Target = Nm(srcL.Name), Name = "Length" }
                : !st.IsInterface && typeof(ICollection<>).MakeGenericType(ScriptTypes.Erase(et)).IsAssignableFrom(ScriptTypes.Erase(st)) ? new MemberExpr { Pos = pos, Target = Nm(srcL.Name), Name = "Count" } : null;
            string r = N("r"), h = N("h"), e = N("e"), i = N("i"), b = N("b");
            var body = new List<Stmt>();
            var before = new List<Stmt>();
            var after = new List<Stmt>();
            string cur = e;
            for (int k = 0; k < stages.Count; k++)
            {
                var (where, lam, outT) = stages[k];
                var x = Inline(lam, cur);
                if (where) body.Add(If(Not(x), new ContinueStmt { Pos = pos }));
                else { string m = N("m" + k); Declare(m, outT, pos); body.Add(Set(m, x)); cur = m; }
            }
            Type acc = rt;
            switch (op)
            {
                case "Count":
                    before.Add(Set(r, Lit(0)));
                    body.Add(tl == null ? Inc(r) : If(Inline(tl, cur), Inc(r)));
                    break;
                case "Any":
                    before.Add(Set(r, Lit(false)));
                    body.Add(If(tl == null ? Lit(true) : Inline(tl, cur), Set(r, Lit(true)), new BreakStmt { Pos = pos }));
                    break;
                case "All":
                    before.Add(Set(r, Lit(true)));
                    body.Add(If(Not(Inline(tl!, cur)), Set(r, Lit(false)), new BreakStmt { Pos = pos }));
                    break;
                case "First": case "FirstOrDefault":
                    Declare(h, TBool, pos);
                    before.Add(Set(h, Lit(false)));
                    before.Add(Set(r, new TypeExpr { Pos = pos, T = rt, Default = true }));
                    body.Add(If(tl == null ? Lit(true) : Inline(tl, cur), Set(r, Nm(cur)), Set(h, Lit(true)), new BreakStmt { Pos = pos }));
                    if (op == "First") after.Add(If(Not(Nm(h)), Throw("System.InvalidOperationException", tl == null ? "Sequence contains no elements" : "Sequence contains no matching element")));
                    break;
                case "Sum":
                {
                    // int / long: checked adds, as Enumerable (floats add in a double, as Enumerable too)
                    acc = rt == typeof(float) ? TDouble : rt;
                    before.Add(Set(r, new CastExpr { Pos = pos, To = acc, Operand = Lit(0) }));
                    string item = cur;
                    if (tl != null) { item = N("v"); Declare(item, rt, pos); body.Add(Set(item, Inline(tl, cur))); } // (the lambda's own arithmetic is not checked)
                    Expr add = new BinaryExpr { Pos = pos, Op = "+", Left = Nm(r), Right = Nm(item) };
                    if (rt == TInt || rt == typeof(long)) add = new CheckedExpr { Pos = pos, Operand = add, On = true };
                    body.Add(Set(r, add));
                    break;
                }
                case "Min": case "Max":
                {
                    Declare(h, TBool, pos);
                    string v = N("v");
                    Declare(v, rt, pos);
                    before.Add(Set(h, Lit(false)));
                    before.Add(Set(r, new TypeExpr { Pos = pos, T = rt, Default = true }));
                    body.Add(Set(v, tl == null ? Nm(cur) : Inline(tl, cur)));
                    body.Add(If(new BinaryExpr { Pos = pos, Op = "||", Left = Not(Nm(h)), Right = new BinaryExpr { Pos = pos, Op = op == "Min" ? "<" : ">", Left = Nm(v), Right = Nm(r) } },
                                Set(r, Nm(v)), Set(h, Lit(true))));
                    after.Add(If(Not(Nm(h)), Throw("System.InvalidOperationException", "Sequence contains no elements")));
                    break;
                }
                case "Aggregate":
                    acc = tm.GetGenericArguments()[1];
                    before.Add(Set(r, seed!));
                    body.Add(Set(r, Inline(tl!, r, cur)));
                    break;
                case "ToList":
                {
                    var nl = new NewExpr { Pos = pos, TypeName = TypeNameOf(rt) };
                    if (count != null && !hasWhere) nl.Args.Add(count); // Select only: as long as the source
                    before.Add(Set(r, nl));
                    body.Add(new ExprStmt { Pos = pos, E = Call(Nm(r), "Add", Nm(cur)) });
                    break;
                }
                case "ToArray":
                {
                    string tn = TypeNameOf(tin);
                    Declare(i, TInt, pos);
                    before.Add(Set(i, Lit(0)));
                    if (count != null && !hasWhere)
                    {
                        // as long as the source: filled by index
                        before.Add(Set(r, new NewArrayExpr { Pos = pos, ElemTypeName = tn, Size = count }));
                        body.Add(Set(r + "[]", Nm(cur)));
                    }
                    else if (count != null)
                    {
                        // Where: a pooled buffer as long as the source, then the part filled (vs a List: 1.56 vs 2.23 ms, PERF_NOTES)
                        var pool = new MemberExpr { Pos = pos, Target = Nm("System.Buffers.ArrayPool<" + tn + ">"), Name = "Shared" };
                        Declare(b, tin.MakeArrayType(), pos);
                        before.Add(Set(b, Call(pool, "Rent", count)));
                        body.Add(Set(b + "[]", Nm(cur)));
                        after.Add(Set(r, new NewArrayExpr { Pos = pos, ElemTypeName = tn, Size = Nm(i) }));
                        after.Add(new ExprStmt { Pos = pos, E = Call(Nm("System.Array"), "Copy", Nm(b), Nm(r), Nm(i)) });
                        after.Add(new ExprStmt { Pos = pos, E = Call(new MemberExpr { Pos = pos, Target = Nm("System.Buffers.ArrayPool<" + tn + ">"), Name = "Shared" }, "Return", Nm(b), Lit(!tin.IsValueType)) });
                    }
                    else
                    {
                        // no length known: a List, then its array
                        string l = N("l");
                        Declare(l, ScriptGenericType.Of(Generic(typeof(List<>), ScriptTypes.Erase(tin)), new[] { tin }), pos); // (List<(int a, int b)>: keeps the names)
                        before.Add(Set(l, new NewExpr { Pos = pos, TypeName = "System.Collections.Generic.List<" + TypeNameOf(tin) + ">" }));
                        body.Add(new ExprStmt { Pos = pos, E = Call(Nm(l), "Add", Nm(cur)) });
                        after.Add(Set(r, Call(Nm(l), "ToArray")));
                    }
                    break;
                }
            }
            // `x[]` above: x[i++] = value
            for (int k = 0; k < body.Count; k++)
                if (body[k] is ExprStmt { E: AssignExpr { Target: NameExpr { Name: var an } } ae } && an.EndsWith("[]"))
                {
                    ae.Target = new IndexExpr { Pos = pos, Target = Nm(an.Substring(0, an.Length - 2)), Args = { Nm(i) } };
                    body.Insert(++k, Inc(i));
                }
            var rl = Declare(r, acc, pos);
            EndStatement();
            var block = new BlockStmt { Pos = pos };
            block.Body.AddRange(before);
            var loopBody = new BlockStmt { Pos = pos };
            loopBody.Body.AddRange(body);
            block.Body.Add(new ForeachStmt { Pos = pos, Name = e, Coll = Nm(srcL.Name), Body = loopBody });
            block.Body.AddRange(after);
            Statement(block);
            if (tl != null) MarkExpanded(tl);
            foreach (var sg in stages) MarkExpanded(sg.Lam);
            if (dst >= 0)
            {
                if (acc != rt) EmitConvert(dst, rl.Slot, acc, rt);
                else EmitMove(dst, rl.Slot, rt);
            }
            _lastInc = _lastMov = -1;
            PopScope(mark);
            EndInstance();
            (_localVal, _localRef, _val, _ref) = saved;
            return true;
        }

        /// <summary>`x => e` (or `(a, x) => e`) whose body can be copied in place: no blocks, nested lambdas, out / ref.</summary>
        static bool Inlinable(LambdaExpr l, int n)
        {
            if (l.Params.Count != n || l.Block != null || l.Body == null || l.BodyStart < 0 || l.IsAsync) return false;
            bool ok = true;
            Walk(l.Body, x => { if (x is LambdaExpr || x is RefArgExpr || x is SpanExpr) ok = false; });
            foreach (var p in l.Params) if (p.Name.Contains("`")) ok = false;
            return ok;
        }

        /// <summary>A fresh copy of the lambda's body with its parameters renamed to the given locals.</summary>
        static Expr Inline(LambdaExpr l, params string[] args)
        {
            var e = Parser.ReparseBody(l);
            Walk(e, x =>
            {
                if (x is NameExpr n) for (int k = 0; k < args.Length; k++) if (n.Name == l.Params[k].Name) { n.Name = args[k]; break; }
            });
            return e;
        }

        /// <summary>The element type of an array or IEnumerable&lt;T&gt;.</summary>
        static Type? ElemOf(Type t)
        {
            if (t.IsArray) return t.GetElementType();
            if (t is ScriptGenericType sg && ScriptGenericType.Untagged(t) is var plain && !(plain is ScriptGenericType))
            {
                // only names among the arguments (List<(int a, int b)>): a host type; the element keeps its names
                var pe = ElemOf(plain);
                foreach (var a in sg.Args) if (pe != null && ScriptGenericType.Untagged(a) == pe) return a;
                return pe;
            }
            if (t is ScriptClassType || t is ScriptGenericType) return null;
            if (t.IsGenericType && t.GetGenericTypeDefinition() == typeof(IEnumerable<>)) return t.GetGenericArguments()[0];
            Type? found = null;
            foreach (var i in t.GetInterfaces())
                if (i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IEnumerable<>)) { if (found != null) return null; found = i.GetGenericArguments()[0]; }
            return found;
        }

        /// <summary>A host type (not a script class / struct, not erased to object).</summary>
        static bool PlainElem(Type t) => !(t is ScriptClassType) && !(ScriptGenericType.Untagged(t) is ScriptGenericType) && t != typeof(object) && !typeof(ScriptObject).IsAssignableFrom(t) && !IsNullable(t);
    }
}
