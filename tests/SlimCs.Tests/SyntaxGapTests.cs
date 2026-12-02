namespace SlimCs.Tests
{
    /// <summary>Syntax found missing by the MiniScript survey (docs/COMPAT_MINISCRIPT.md).</summary>
    public class SyntaxGapTests
    {
        [Theory]
        // a delegate type declared in a class (default values: callers pass every argument)
        [InlineData("class P { delegate int Step(int x, bool twice = false); Step s = (x, t) => t ? x * 2 : x; public int Run() => s(5, true); } return new P().Run();", 10)]
        // out in a delegate: Func<.., Ref<V>, ..>, called with out as a script function
        [InlineData("delegate bool TryF(int k, out int v); bool Impl(int k, out int v) { v = k * 2; return true; } TryF f = Impl; int r = 0; bool ok = f(3, out r); return r * 100 + (ok ? 1000 : 0);", 1600)]
        [InlineData("class M { public delegate bool Over(int k, out int v); public Over o; public int Get(int k) { if (o != null && o(k, out int v)) return v; return -1; } } bool Twice(int k, out int v) { v = k * 2; return k > 0; } var m = new M(); int a = m.Get(4); m.o = Twice; return a * 100 + m.Get(4);", -92)]
        // `var` as a name
        [InlineData("int var = 3; var x = var + 1; return x * var;", 12)]
        // sizeof of the built-in value types
        [InlineData("return sizeof(int) * 100 + sizeof(long) * 10 + sizeof(byte);", 481)]
        // lock: Monitor.Enter / Exit around a try / finally
        [InlineData("var o = new object(); int n = 0; lock (o) { n++; } lock (o) n += 2; return n;", 3)]
        [InlineData("var o = new object(); int n = 0; try { lock (o) { throw new System.Exception(); } } catch { } lock (o) n = System.Threading.Monitor.IsEntered(o) ? 1 : 2; return n;", 1)]
        // a type nested in a generic type: fields, properties, locals
        [InlineData("using System.Collections.Generic; class M { Dictionary<string, int> d = new Dictionary<string, int> { [\"a\"] = 1, [\"bb\"] = 2 }; public Dictionary<string, int>.KeyCollection Keys { get { return d.Keys; } } } int n = 0; foreach (var k in new M().Keys) n += k.Length; Dictionary<string, int>.KeyCollection ks = new M().Keys; return n * 10 + ks.Count;", 32)]
        [InlineData("using System.Collections.Generic; var l = new List<int> { 4, 5 }; List<int>.Enumerator e = l.GetEnumerator(); e.MoveNext(); return e.Current;", 4)]
        public void Works(string code, int expected) => Assert.Equal(expected, SlimScript.Run(code));
    }
}
