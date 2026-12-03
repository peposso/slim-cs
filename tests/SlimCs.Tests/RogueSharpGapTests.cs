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
}
