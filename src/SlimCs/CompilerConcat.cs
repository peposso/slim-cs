using System;
using System.Collections.Generic;

namespace SlimCs
{
    internal sealed partial class Compiler
    {
        int _tryDepth;                      // inside a try of the function being compiled (CompilerTry.Try)
        HashSet<string>? _capturedNames;    // names a lambda / local function of the function being compiled reads or writes
        int _sbCount;
        Stmt? _sbLoop; // the loop StringBuilderLoop is compiling (Statement compiles it as usual)

        /// <summary>
        /// `s += e` in a loop (docs/PERF_NOTES.md (GC P1-4)): the loop appends to a StringBuilder made from s and s gets its string after
        /// the loop (O(n) instead of O(n^2)). Only where nothing can see s in between: s is a string variable of this function
        /// declared before the loop, the loop has no other use of s (condition and step included), no return / try / lambda,
        /// the loop is not inside a try, and no lambda or local function uses s. Returns false (nothing emitted) otherwise.
        /// </summary>
        bool StringBuilderLoop(Stmt loop)
        {
            if (_tryDepth > 0 || _capturedNames == null) return false;
            string? name = null;
            var appends = new List<ExprStmt>();
            int uses = 0;
            bool bad = false;
            Walk(loop, x =>
            {
                switch (x)
                {
                    case ReturnStmt: case TryStmt: case LambdaExpr: case FuncDeclStmt: bad = true; break;
                    case ExprStmt { IsResult: false, E: AssignExpr { Op: "+=", Target: NameExpr tn } } es when name == null || tn.Name == name:
                        if (name == null && !(_locals.TryGetValue(tn.Name, out var l) && l.Type == typeof(string) && l.Global == null && l.Func == null && l.LamDepth == _lamDepth && !_capturedNames.Contains(tn.Name))) break;
                        name = tn.Name;
                        appends.Add(es);
                        break;
                }
            });
            if (bad || name == null) return false;
            Walk(loop, x => { if (x is NameExpr n && n.Name == name) uses++; });
            if (uses != appends.Count) return false; // s is read somewhere else in the loop (or in a value appended to it)

            int pos = loop.Pos;
            string sb = "`sb" + _sbCount++;
            var sbType = typeof(System.Text.StringBuilder);
            var saved = new List<Expr>(appends.Count);
            foreach (var es in appends)
            {
                var a = (AssignExpr)es.E;
                saved.Add(a);
                // "" + e: the same conversion to string as s + e
                var str = new BinaryExpr { Pos = a.Pos, Op = "+", Left = new LitExpr { Pos = a.Pos, Value = "", Type = typeof(string) }, Right = a.Value };
                es.E = new CallExpr { Pos = a.Pos, Callee = new MemberExpr { Pos = a.Pos, Target = new NameExpr { Pos = a.Pos, Name = sb }, Name = "Append" }, Args = new List<Expr> { str } };
            }
            int mark = PushScope();
            try
            {
                var decl = new DeclStmt { Pos = pos, DeclType = sbType };
                decl.Vars.Add((sb, new NewExpr { Pos = pos, TypeName = "System.Text.StringBuilder", Args = new List<Expr> { new NameExpr { Pos = pos, Name = name } } }, pos));
                Statement(decl);
                var savedLoop = _sbLoop; _sbLoop = loop;
                try { Statement(loop); } finally { _sbLoop = savedLoop; }
                var back = new CallExpr { Pos = pos, Callee = new MemberExpr { Pos = pos, Target = new NameExpr { Pos = pos, Name = sb }, Name = "ToString" } };
                Statement(new ExprStmt { Pos = pos, E = new AssignExpr { Pos = pos, Op = "=", Target = new NameExpr { Pos = pos, Name = name }, Value = back } });
            }
            finally
            {
                for (int i = 0; i < appends.Count; i++) appends[i].E = saved[i]; // the loop may be compiled again (inlining)
                PopScope(mark);
            }
            return true;
        }
    }
}
