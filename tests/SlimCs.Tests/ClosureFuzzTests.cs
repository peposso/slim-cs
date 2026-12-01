using SlimCs;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Xunit;
using Xunit.Abstractions;

namespace SlimCs.Tests;

/// <summary>
/// Random programs of scopes (blocks, if, switch, try, for (its header too), foreach, while, do), closures (made in them,
/// changed after, sharing variables, returned by functions, nested) and lambdas that are not closures (call-only, ForEach),
/// run by SlimCs and by C# itself (Roslyn): the same value. Seeds are fixed; a failure prints its program.
/// </summary>
public class ClosureFuzzTests
{
    readonly ITestOutputHelper _out;
    public ClosureFuzzTests(ITestOutputHelper o) { _out = o; }

    const int Programs = 300;

    sealed class Gen
    {
        readonly Random _r;
        readonly StringBuilder _sb = new StringBuilder();
        readonly List<(string Name, bool Mutable)> _vis = new List<(string, bool)>();
        int _id, _size, _loops, _tries; // _loops: break / continue allowed; _tries: inside a try with a catch (throw allowed)
        public Gen(int seed) { _r = new Random(seed); }

        string New(string p) => p + (_id++);
        int N(int max) => _r.Next(max);

        string Term()
        {
            if (_vis.Count == 0 || N(4) == 0) return (N(9) + 1).ToString();
            var v = _vis[N(_vis.Count)].Name;
            return N(3) == 0 ? $"{v} * {N(4) + 2}" : v;
        }

        string Expr()
        {
            var s = Term();
            for (int k = N(3); k > 0; k--) s += (N(3) == 0 ? " - " : " + ") + Term();
            return s;
        }

        string? Mutable()
        {
            var m = _vis.Where(v => v.Mutable).ToList();
            return m.Count == 0 ? null : m[N(m.Count)].Name;
        }

        void Line(int ind, string s) => _sb.Append(' ', ind * 4).Append(s).Append('\n');

        void Block(int ind, int depth)
        {
            int mark = _vis.Count;
            for (int k = N(3) + 1; k > 0 && _size < 60; k--) Stmt(ind, depth);
            _vis.RemoveRange(mark, _vis.Count - mark);
        }

        void Declare(int ind)
        {
            var v = New("v");
            Line(ind, $"int {v} = {Expr()};");
            _vis.Add((v, true));
        }

        void Stmt(int ind, int depth)
        {
            _size++;
            int kind = N(depth >= 3 ? 6 : 18);
            switch (kind)
            {
                case 0: case 1: Declare(ind); break;
                case 2: Closure(ind); break;
                case 3: Closure(ind); break;
                case 4:
                {
                    var m = Mutable();
                    if (m == null) Declare(ind);
                    else Line(ind, N(2) == 0 ? $"{m} += {N(5) + 1};" : $"{m} = {m} * 2 + {Term()};");
                    break;
                }
                case 5: NotClosure(ind); break;
                case 6:
                    { int mark = _vis.Count; Line(ind, "{"); Declare(ind + 1); Block(ind + 1, depth + 1); Line(ind, "}"); _vis.RemoveRange(mark, _vis.Count - mark); }
                    break;
                case 7:
                    Line(ind, $"if (({Expr()}) % 2 == 0)"); Line(ind, "{"); Block(ind + 1, depth + 1); Line(ind, "}");
                    Line(ind, "else"); Line(ind, "{"); Block(ind + 1, depth + 1); Line(ind, "}");
                    break;
                case 8:
                {
                    var i = New("i");
                    string upd = N(3) == 0 ? $"fs.Add(() => {i} * 100), {i}++" : $"{i}++";
                    string cond = N(4) == 0 ? $"{i} < {N(3) + 1} && Keep(fs, () => {i} + 1000)" : $"{i} < {N(3) + 1}";
                    _vis.Add((i, false));
                    Line(ind, $"for (int {i} = 0; {cond}; {upd})"); Line(ind, "{"); _loops++; Block(ind + 1, depth + 1); _loops--; Line(ind, "}");
                    _vis.RemoveAt(_vis.FindIndex(v => v.Name == i));
                    break;
                }
                case 9:
                {
                    var e = New("e");
                    Line(ind, $"foreach (var {e} in new[] {{ {Expr()}, {Expr()} }})");
                    _vis.Add((e, false));
                    Line(ind, "{"); _loops++; Block(ind + 1, depth + 1); _loops--; Line(ind, "}");
                    _vis.RemoveAt(_vis.FindIndex(v => v.Name == e));
                    break;
                }
                case 10:
                {
                    var w = New("w");
                    Line(ind, $"int {w} = 0;");
                    Line(ind, $"while ({w} < {N(3) + 1})"); Line(ind, "{");
                    var v = New("v"); Line(ind + 1, $"int {v} = {w} * 7 + {Expr()};"); Line(ind + 1, $"{w}++;");
                    _vis.Add((w, false)); _vis.Add((v, true));
                    _loops++; Block(ind + 1, depth + 1); _loops--;
                    _vis.RemoveAt(_vis.FindIndex(x => x.Name == v));
                    Line(ind, "}");
                    break;
                }
                case 11:
                {
                    var d = New("d");
                    Line(ind, $"int {d} = 0;");
                    Line(ind, "do"); Line(ind, "{");
                    var v = New("v"); Line(ind + 1, $"int {v} = {d} + {Expr()};"); Line(ind + 1, $"{d}++;");
                    _vis.Add((d, false)); _vis.Add((v, true));
                    _loops++; Block(ind + 1, depth + 1); _loops--;
                    _vis.RemoveAt(_vis.FindIndex(x => x.Name == v));
                    Line(ind, $"}} while ({d} < {N(3) + 1});");
                    break;
                }
                case 12:
                    Line(ind, $"switch (({Expr()}) % 3)"); Line(ind, "{");
                    foreach (var c in new[] { "case 0:", "case 1:", "default:" })
                    {
                        Line(ind + 1, c); Line(ind + 1, "{"); Block(ind + 2, depth + 1); Line(ind + 2, "break;"); Line(ind + 1, "}");
                    }
                    Line(ind, "}");
                    break;
                case 13:
                    Line(ind, "try"); Line(ind, "{"); Block(ind + 1, depth + 1); Line(ind, "}");
                    { int sl = _loops; _loops = 0; Line(ind, "finally"); Line(ind, "{"); Block(ind + 1, depth + 1); Line(ind, "}"); _loops = sl; } // (no break out of a finally)
                    break;
                case 14:
                    // leave a loop early (the counters go up before the body: continue cannot spin), or throw to a catch
                    if (_loops > 0 && (_tries == 0 || N(2) == 0)) Line(ind, $"if (({Expr()}) % 3 == 0) {(N(2) == 0 ? "break" : "continue")};");
                    else if (_tries > 0) Line(ind, $"if (({Expr()}) % 3 == 0) throw new Exception();");
                    else Closure(ind);
                    break;
                case 15:
                {
                    int saved = _loops; _loops = 0; // (a break inside the try leaves... keep it simple: none crosses the try)
                    Line(ind, "try"); Line(ind, "{"); _tries++; Block(ind + 1, depth + 1); _tries--; Line(ind, "}");
                    Line(ind, "catch (Exception)"); Line(ind, "{"); Block(ind + 1, depth + 1); Line(ind, "}");
                    _loops = saved;
                    break;
                }
                default: Closure(ind); break;
            }
        }

        void Closure(int ind)
        {
            switch (N(9))
            {
                case 0: Line(ind, $"fs.Add(() => {Expr()});"); break;
                case 1:
                {
                    var m = Mutable();
                    Line(ind, m == null ? $"fs.Add(() => {Expr()});" : $"fs.Add(() => {{ {m} += {N(5) + 1}; return {Expr()}; }});");
                    break;
                }
                case 2:
                {
                    var g = New("g");
                    Line(ind, $"Func<int> {g} = () => {Expr()};");
                    Line(ind, $"fs.Add(() => {g}() + {N(9)});");
                    break;
                }
                case 3: Line(ind, $"fs.Add(Mk({Expr()}));"); break;
                case 4: Line(ind, $"fs.AddRange(Pair({Expr()}));"); break;
                case 5: Line(ind, $"AddLoop(fs, {Expr()});"); break;
                case 7: Line(ind, $"fs.Add(Early({Expr()}));"); break;
                case 8:
                {
                    var m = Mutable();
                    Line(ind, m == null ? $"SumUp(fs, {Expr()});" : $"{m} = SumUp(fs, {Expr()}) % 1000;");
                    break;
                }
                default:
                {
                    // nested: a closure that makes and calls another, over a variable of its own
                    var z = New("z");
                    Line(ind, $"fs.Add(() => {{ int {z} = {Expr()}; Func<int> h = () => {z}++ + 1; h(); return h() + {z}; }});");
                    break;
                }
            }
        }

        void NotClosure(int ind)
        {
            var m = Mutable();
            if (m == null) { Declare(ind); return; }
            if (N(2) == 0)
            {
                var h = New("h");
                Line(ind, $"Func<int, int> {h} = x => x + {Expr()};");
                Line(ind, $"{m} = {h}({m}) % 1000;");
            }
            else Line(ind, $"new List<int> {{ {Expr()}, {Expr()} }}.ForEach(x => {m} += x % 100);");
        }

        public string Body()
        {
            Line(1, "var fs = new List<Func<int>>();");
            Line(1, "bool Keep(List<Func<int>> l, Func<int> f) { if (l.Count < 40) l.Add(f); return true; }");
            Line(1, "Func<int> Mk(int p) { int q = p % 100; return () => q++ + p; }");
            Line(1, "Func<int>[] Pair(int p) { int c = p % 50; return new Func<int>[] { () => ++c, () => c * 2 }; }");
            Line(1, "void AddLoop(List<Func<int>> l, int p) { for (int k = 0; k < 2; k++) { int j = k + p % 10; l.Add(() => j * 10 + k); } }");
            // returns from inside loops (their Envs left open), called again later
            Line(1, "Func<int> Early(int p) { int u = p % 7; for (int k = 0; k < 3; k++) { int m = k + u; if (k == (p & 1) + 1) return () => m * 7 + u++; } return () => u; }");
            Line(1, "int SumUp(List<Func<int>> l, int p) { int t = p % 13; foreach (var x in new[] { 1, 2, 3 }) { int y = x * t; l.Add(() => y + t); if (x == 2) return t + y; } return 0; }");
            Declare(1);
            Block(1, 0);
            Line(1, "int r = fs.Count;");
            Line(1, "for (int pass = 0; pass < 2; pass++) foreach (var f in fs) r = r * 31 + f();");
            return _sb.ToString();
        }
    }

    [Fact]
    public void SameAsCSharp()
    {
        var bodies = new string[Programs];
        for (int s = 0; s < Programs; s++) bodies[s] = new Gen(s).Body();

        // C#: one compilation, a class per program
        var cs = new StringBuilder("using System; using System.Collections.Generic;\n");
        for (int s = 0; s < Programs; s++) cs.Append($"public static class P{s} {{ public static int Run() {{\n{bodies[s]}    return r;\n}} }}\n");
        var refs = AppDomain.CurrentDomain.GetAssemblies().Where(a => !a.IsDynamic && a.Location != "").Select(a => MetadataReference.CreateFromFile(a.Location));
        var comp = CSharpCompilation.Create("Fuzz", new[] { CSharpSyntaxTree.ParseText(cs.ToString()) }, refs, new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        using var ms = new System.IO.MemoryStream();
        var emit = comp.Emit(ms);
        Assert.True(emit.Success, string.Join("\n", emit.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).Take(5)));
        var asm = System.Reflection.Assembly.Load(ms.ToArray());

        int failed = 0;
        for (int s = 0; s < Programs; s++)
        {
            int expected = (int)asm.GetType("P" + s)!.GetMethod("Run")!.Invoke(null, null)!;
            string src = "using System.Collections.Generic;\n" + bodies[s] + "    r\n";
            string? why = null;
            try
            {
                var p = new SlimScript().Parse(src);
                object? a = p.Run(), b = p.Run();
                int c = SlimScript.Compile<int, int>("n", src)(0);
                if (!Equals(a, expected)) why = $"Run {a}";
                else if (!Equals(b, expected)) why = $"second Run {b}";
                else if (c != expected) why = $"Compile {c}";
            }
            catch (Exception e) { why = e.GetType().Name + ": " + e.Message; }
            if (why != null && Environment.GetEnvironmentVariable("FUZZ_DUMP") is string dir) System.IO.File.WriteAllText(System.IO.Path.Combine(dir, $"seed{s}.txt"), bodies[s]);
            if (why != null && failed++ < 3) _out.WriteLine($"seed {s}: C# {expected}, SlimCs {why}\n{src}");
        }
        Assert.True(failed == 0, $"{failed} of {Programs} programs differ (see output)");
    }
}
