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
        // nested types used as Outer.Name
        [InlineData("class TAC { public class Machine { public int N = 7; } public enum Kind { A, B } } TAC.Machine m = new TAC.Machine(); return m.N * 10 + (int)TAC.Kind.B;", 71)]
        // object's methods on a script object
        [InlineData("class A { } var a = new A(); var b = a; return (a.GetType().Name == \"A\" ? 100 : 0) + (a.Equals(b) ? 10 : 0) + (a.GetHashCode() == b.GetHashCode() ? 1 : 0);", 111)]
        // LINQ over an array of script objects: the lambda sees the script type (TKey stays its own)
        [InlineData("using System.Linq; class KV { public int k; public string s; } KV[] arr = { new KV { k = 3, s = \"c\" }, new KV { k = 1, s = \"a\" } }; return arr.OrderBy(a => a.k).First().k * 10 + arr.Where(a => a.k > 1).Count();", 11)]
        [InlineData("using System.Linq; using System.Collections.Generic; class Key { public int v; } class KV { public Key key; } class Cmp : IComparer<Key> { public int Compare(Key a, Key b) => a.v - b.v; } var arr = new KV[] { new KV { key = new Key { v = 5 } }, new KV { key = new Key { v = 2 } } }; return arr.OrderBy(a => a.key, new Cmp()).First().key.v;", 2)]
        // a script method as a delegate value in a declaration
        [InlineData("class P { delegate int Lv(int x); int Twice(int x) => x * 2; public int Run() { Lv f = Twice; return f(4); } } return new P().Run();", 8)]
        // default values: of a delegate type, and of a virtual method called through the base
        [InlineData("class P { delegate int Lv(int x, int y = 10); int Add(int x, int y) => x + y; public int Run() { Lv f = Add; return f(1) + f(1, 2); } } return new P().Run();", 14)]
        [InlineData("class V { public virtual string Code(int vm, int lim = -1) { return \"v\"; } } class N : V { public override string Code(int vm, int lim = -1) { return vm + \":\" + lim; } } V d = new N(); return d.Code(3).Length;", 4)]
        // static initializers run first, a class after those its initializers use (C# runs each on first use)
        [InlineData("return R.X + Q.Y; class R { public static int X = Q.Y * 10; } class Q { public static int Y = 5; static Q() { Y += 0; } }", 55)]
        // a script class as IEqualityComparer<T>; Equals / GetHashCode / ToString of script objects seen by the host
        [InlineData("using System.Collections.Generic; class K { public int v; } class Cmp : IEqualityComparer<K> { public bool Equals(K a, K b) => a.v == b.v; public int GetHashCode(K a) => a.v; } var d = new Dictionary<K, int>(new Cmp()); d[new K { v = 1 }] = 5; return d[new K { v = 1 }];", 5)]
        [InlineData("using System.Collections.Generic; class V { } struct VP { public V a; public V b; public override bool Equals(object o) { if (o is VP p) return ReferenceEquals(a, p.a) && ReferenceEquals(b, p.b); return false; } public override int GetHashCode() => 7; } var x = new V(); var y = new V(); var hs = new HashSet<VP>(); hs.Add(new VP { a = x, b = y }); return (hs.Contains(new VP { a = x, b = y }) ? 10 : 0) + (hs.Contains(new VP { a = y, b = x }) ? 1 : 0);", 10)]
        [InlineData("class L { public int n = 3; public override string ToString() => \"[line \" + n + \"]\"; } return string.Format(\"at {0}\", new L()).Length;", 11)]
        public void Works(string code, int expected) => Assert.Equal(expected, SlimScript.Run(code));
    }
}
