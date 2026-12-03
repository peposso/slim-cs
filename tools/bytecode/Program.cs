// Writes the disassembly of sample scripts (and MiniScript's, when tools/gen_miniscript_bench.py made it) to args[0].
// A cleanup of the compiler should leave it unchanged: tools/bytecode_diff.sh compares two revisions.
using System;
using System.IO;
using System.Text;
using SlimCs;

const string U = "using System; using System.Collections.Generic; using System.Linq; ";
var scripts = new (string Name, string Code)[]
{
    ("tuples", U + "var l = new List<(int a, int b)>(); for (int i = 0; i < 10; i++) l.Add((i, i * 2)); long s = 0; foreach (var t in l) s += t.a + t.b; s += l.Sum(t => t.b); for (int i = 0; i < l.Count; i++) s += l[i].a; return s;"),
    ("linq", U + "var a = new[] { 3, 1, 2 }; var r = a.Where(x => x > 1).Select(x => x * 2).ToArray(); return r.Sum() + a.Count(x => x > 0);"),
    ("classes", U + "class P { public int X; public virtual int F(int y) => X + y; } class Q : P { public override int F(int y) => X * y; } P p = new Q { X = 3 }; int s = 0; for (int i = 0; i < 10; i++) s += p.F(i); return s;"),
    ("dict", U + "var d = new Dictionary<string, int> { [\"a\"] = 1 }; int s = 0; foreach (var kv in d) s += kv.Value + kv.Key.Length; return s;"),
    ("closures", U + "var fs = new List<Func<int>>(); for (int i = 0; i < 3; i++) { int j = i; fs.Add(() => j); } return fs.Sum(f => f());"),
    ("delegates", U + "delegate int D(int x, int y = 3); D d = (x, y) => x + y; return d(1);"),
};
var sb = new StringBuilder();
foreach (var (name, code) in scripts) sb.Append("== ").AppendLine(name).AppendLine(new SlimScript().Parse(code).Disassemble());
var ms = Type.GetType("SlimCs.Workloads.MiniScriptBench");
if (ms?.GetField("Script")?.GetValue(null) is string msSrc)
    sb.AppendLine("== MiniScript").AppendLine(new SlimScript().Parse("string suite = \"\";\n" + msSrc).Disassemble());
File.WriteAllText(args[0], sb.ToString());
Console.WriteLine($"{args[0]}: {sb.Length} chars{(ms == null ? " (no MiniScript: tools/gen_miniscript_bench.py)" : "")}");
