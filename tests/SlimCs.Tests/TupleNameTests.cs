namespace SlimCs.Tests;

/// <summary>Tuple element names belong to the tuple's type (ScriptTupleType), not to the whole script.</summary>
public class TupleNameTests
{
    const string U = "using System; using System.Collections.Generic; using System.Linq; ";

    [Theory]
    [InlineData("(int a, int b) p = (1, 2); (int b, int a) q = (3, 4); return \"\" + p.a + p.b + q.a + q.b;", "1243")]
    [InlineData("(int X, string Y) F() => (1, \"y\"); (string Y, int X) G() => (\"g\", 2); return F().Y + F().X + G().Y + G().X;", "y1g2")]
    [InlineData("var l = new List<(int a, int b)> { (1, 2) }; (int b, int a) q = (3, 4); return \"\" + l[0].a + l[0].b + q.a;", "124")]
    [InlineData("(int a, int b)[] arr = { (5, 6) }; (int b, int a) q = (3, 4); foreach (var e in arr) return \"\" + e.a + e.b + q.b; return \"\";", "563")]
    [InlineData("var l = new List<(int a, int b)> { (1, 2), (3, 4) }; (int b, int a) q = (0, 0); return string.Join(\",\", l.Select(t => t.b));", "2,4")]
    [InlineData("(int a, int b) p = (1, 2); var r = p; (int b, int a) q = (3, 4); return \"\" + r.b + q.b;", "23")]
    [InlineData("class C { public (int a, int b) P = (1, 2); } (int b, int a) q = (3, 4); var c = new C(); return \"\" + c.P.b + q.b;", "23")]
    [InlineData("class E { public int Hp = 7; } (E e, int n) t = (new E(), 2); (int e, int n) u = (1, 3); return \"\" + t.e.Hp + t.n + u.e;", "721")]
    [InlineData("(int a, (int b, int c) d) t = (1, (2, 3)); (int c, int b) u = (4, 5); return \"\" + t.a + t.d.b + t.d.c + u.c;", "1234")]
    [InlineData("(int a, int b) p = (1, 2); (int, int) q = p; (int b, int a) r = q; return \"\" + r.b + r.a;", "12")]
    [InlineData("var l = new List<(int a, int b)> { (1, 2), (3, 4) }; (int b, int a) u = (0, 0); var r = l.Where(t => t.a > 1).ToArray(); var q = l.Select(t => t).ToList(); return \"\" + r[0].b + q[0].b + l.Sum(t => t.b);", "426")]
    [InlineData("var arr = new (int a, int b)[3]; arr[1] = (4, 5); (int b, int a) u = (0, 0); return \"\" + arr.Length + arr[1].b + arr[0].a;", "350")]
    [InlineData("var arr = new (int, string)[] { (1, \"x\") }; return arr[0].Item2;", "x")]
    public void NamesAreScopedToTheirType(string code, string expected) => Assert.Equal(expected, SlimScript.Run(U + code)!.ToString());
}
