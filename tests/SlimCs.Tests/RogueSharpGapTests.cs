namespace SlimCs.Tests;

/// <summary>Forms RogueSharp (docs/COMPAT_ROGUESHARP.md) needed: each as small as it gets.</summary>
public class RogueSharpGapTests
{
    const string U = "using System; using System.Collections.Generic; ";

    [Theory]
    // a generic type used above its declaration (ParserGenerics: the copies go where it was, not at a stale index)
    [InlineData("namespace N { public class U { public Q<int> q = new Q<int>(); public Q<string> s = new Q<string>(); } } namespace M { public class Q<T> { public T V; } } return new N.U().q.V + (new N.U().s.V == null ? 1 : 0);", 1)]
    // a generic interface
    [InlineData("public interface IBox<T> { T Get(); } public class B : IBox<int> { public int Get() => 7; } IBox<int> b = new B(); return b.Get();", 7)]
    // two generic types of one name and different arity
    [InlineData("public class P<T> { public int N = 1; } public class P<T, U> { public int N = 2; } return new P<int>().N * 10 + new P<int, string>().N;", 12)]
    // an array field with an initializer list
    [InlineData("public class C { int[][] d = { new[] { 1, 2 }, new[] { 3 } }; public int S() => d[0][1] + d[1][0]; } return new C().S();", 5)]
    // new S() of a struct with only constructors that take arguments: its zero value; `: this()`
    [InlineData("public struct P { public int X, Y; public P(int x, int y) : this() { X = x; Y = y; } } var z = new P(); var q = new P(2, 3); return z.X + z.Y + q.X * q.Y;", 6)]
    [InlineData("public struct P { public int X; public P(int x) { X = x; } public static P Zero { get; } = new P(); } return P.Zero.X + new P(4).X;", 4)]
    // Equals(a, b) and a bare GetType() inside a class
    [InlineData("public class C { public int V; public static bool Same(C a, C b) => Equals(a, b); public bool T(object o) => o.GetType() == GetType(); } var c = new C(); return (C.Same(c, c) ? 1 : 0) + (C.Same(c, new C()) ? 10 : 0) + (c.T(new C()) ? 100 : 0);", 101)]
    // a function inlined into an iterator body returns to its call
    [InlineData("public class C { public static bool Big(int x) { return x > 2; } } IEnumerable<int> F(int[] a) { foreach (var x in a) if (C.Big(x)) yield return x; } int s = 0; foreach (var v in F(new[] { 1, 3, 5 })) s += v; return s;", 8)]
    // Activator.CreateInstance<T>() of a script class
    [InlineData("public class Cell { public int X = 9; } public class M<T> where T : Cell { public T Make() => Activator.CreateInstance<T>(); } return new M<Cell>().Make().X;", 9)]
    public void Forms(string code, int expected) => Assert.Equal(expected, SlimScript.Run(U + code));

    [Theory]
    [InlineData("int Sum(params int[] xs) { int s = 0; foreach (var x in xs) s += x; return s; } return (Sum() + Sum(1) + Sum(2, 3) + Sum(new[] { 10, 20 })).ToString();", "36")]
    [InlineData("string J(string sep, params string[] xs) => string.Join(sep, xs); return J(\"-\", \"a\", \"b\", \"c\") + J(\"+\") + J(\",\", new[] { \"x\" });", "a-b-cx")]
    [InlineData("class K { int[] s; public K(params int[] series) { s = series; } public int N => s.Length; } return (new K(1, 2, 3).N * 10 + new K().N).ToString();", "30")]
    [InlineData("class M { public virtual int F(params int[] a) => a.Length; } class N : M { public override int F(params int[] a) => a.Length * 10; } M m = new N(); return (m.F(1, 2) + new M().F(5)).ToString();", "21")]
    [InlineData("int C(params object[] xs) => xs.Length; return C(1, \"a\", null).ToString();", "3")]
    public void Params(string code, string expected) => Assert.Equal(expected, SlimScript.Run(U + code)!.ToString());

    [Theory]
    [InlineData("var r = from x in new[] { 3, 1, 2 } select x * 10; return string.Join(\",\", r);", "30,10,20")]
    [InlineData("var r = from x in Enumerable.Range(0, 10) where x % 2 == 0 where x > 2 select x; return string.Join(\",\", r);", "4,6,8")]
    [InlineData("var r = from s in new[] { \"bb\", \"a\", \"ccc\", \"dd\" } orderby s.Length descending, s select s.ToUpper(); return string.Join(\",\", r);", "CCC,BB,DD,A")]
    [InlineData("class P { public int A; } var ps = new List<P> { new P { A = 2 }, new P { A = 1 } }; return string.Join(\",\", (from p in ps orderby p.A select new P { A = p.A * 3 }).Select(p => p.A));", "3,6")]
    [InlineData("object[] os = { 1, 2 }; return (from int i in os select i + 1).Sum().ToString();", "5")]
    [InlineData("var r = (from x in new[] { 1, 2, 3 } select (from y in new[] { 10, 20 } select x * y).Sum()).ToList(); return string.Join(\",\", r);", "30,60,90")]
    public void QuerySyntax(string code, string expected) => Assert.Equal(expected, SlimScript.Run(U + "using System.Linq; " + code)!.ToString());

    [Theory]
    [InlineData("var a = new int[3, 4]; for (int x = 0; x < 3; x++) for (int y = 0; y < 4; y++) a[x, y] = x * 10 + y; return (a[2, 3] + a.GetLength(0) * 1000 + a.GetLength(1) * 100 + a.Length * 10000).ToString();", "123423")]
    [InlineData("int[,] a = new int[2, 2]; a[1, 0] += 5; a[1, 0]++; return a[1, 0].ToString();", "6")]
    [InlineData("class C { public int V; } var g = new C[2, 3]; g[1, 2] = new C { V = 7 }; g[1, 2].V += 1; return (g[1, 2].V + (g[0, 0] == null ? 100 : 0)).ToString();", "108")]
    [InlineData("class M<T> where T : new() { T[,] cells; public M(int w, int h) { cells = new T[w, h]; for (int x = 0; x < w; x++) for (int y = 0; y < h; y++) cells[x, y] = new T(); } public T Get(int x, int y) => cells[x, y]; } class Cell { public int X = 3; } return new M<Cell>(2, 2).Get(1, 1).X.ToString();", "3")]
    [InlineData("var a = new string[2, 2]; a[0, 1] = \"b\"; a[1, 0] = \"c\"; return string.Join(\",\", a.Select(s => s ?? \"-\"));", "-,b,c,-")]
    [InlineData("var a = new int[2, 2]; try { a[2, 0] = 1; return \"no\"; } catch (IndexOutOfRangeException) { return \"oob\"; }", "oob")]
    [InlineData("double[,] w = new double[2, 3]; w[1, 2] = 1.5; double s = 0; foreach (var v in w) s += v; return s.ToString();", "1.5")]
    public void TwoDimensionalArrays(string code, string expected) => Assert.Equal(expected, SlimScript.Run(U + "using System.Linq; " + code)!.ToString());

    [Theory]
    // two type parameters, inferred from the generic type instances the parameters name
    [InlineData("public interface IMake<TA, TB> { TA Make(TB b); } public class M : IMake<string, int> { public string Make(int b) => \"m\" + b; } public static class F { public static TA Run<TA, TB>(IMake<TA, TB> m, TB b) => m.Make(b); } return F.Run(new M(), 4);", "m4")]
    // explicit type arguments of two
    [InlineData("public static class F { public static string Pair<TA, TB>(TA a, TB b) => a + \"/\" + b; } return F.Pair<int, string>(1, \"x\") + F.Pair<string, int>(\"y\", 2);", "1/xy/2")]
    // type parameters not in the parameters: a copy per call's type arguments
    [InlineData("public static class F { public static string Name<T>() => typeof(T).Name; } return F.Name<int>() + F.Name<string>();", "Int32String")]
    // a generic method of a generic class, and one an interface declares
    [InlineData("public interface IBox<T> { TOut Conv<TOut>() where TOut : new(); } public class P { public int V = 5; } public class Box<T> : IBox<T> { public TOut Conv<TOut>() where TOut : new() => new TOut(); } IBox<int> b = new Box<int>(); return b.Conv<P>().V.ToString() + new Box<string>().Conv<P>().V;", "55")]
    public void GenericMethods(string code, string expected) => Assert.Equal(expected, SlimScript.Run(U + code)!.ToString());
}
