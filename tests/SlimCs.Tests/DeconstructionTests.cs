namespace SlimCs.Tests;

/// <summary>Deconstruction (Parser.Deconstruction): a temp, then each target from ItemK (a KeyValuePair: Key / Value).</summary>
public class DeconstructionTests
{
    const string U = "using System; using System.Collections.Generic; using System.Linq; ";

    [Theory]
    [InlineData("var t = (1, \"a\"); var (x, y) = t; return y + x;", "a1")]
    [InlineData("(int x, string y) = (1, \"a\"); return y + x;", "a1")]
    [InlineData("(var x, string y) = (2, \"b\"); return y + x;", "b2")]
    [InlineData("var (x, _) = (3, \"c\"); return x.ToString();", "3")]
    [InlineData("int a = 1, b = 2; (a, b) = (b, a); return (a * 10 + b).ToString();", "21")]
    [InlineData("int a = 0; (a, int c) = (5, 6); return (a * 10 + c).ToString();", "56")]
    [InlineData("var kv = new KeyValuePair<string, int>(\"a\", 1); var (k, v) = kv; return k + v;", "a1")]
    [InlineData("var d = new Dictionary<string, int> { [\"a\"] = 1, [\"b\"] = 2 }; string s = \"\"; foreach (var (k, v) in d) s += k + v; return s;", "a1b2")]
    [InlineData("var l = new List<(int, string)> { (1, \"a\") }; string s = \"\"; foreach (var (n, m) in l) s += m + n; return s;", "a1")]
    [InlineData("var l = new List<(int A, string B)> { (1, \"a\") }; string s = \"\"; foreach ((int n, string m) in l) s += m + n; return s;", "a1")]
    [InlineData("var fs = new List<Func<int>>(); foreach (var (n, _) in new[] { (1, 0), (2, 0) }) fs.Add(() => n); return string.Join(\",\", fs.Select(f => f()));", "1,2")]
    [InlineData("string F((int, string) t) { var (n, s) = t; return s + n; } return F((4, \"d\"));", "d4")]
    [InlineData("enum Kind { A, B } var d = new Dictionary<string, Kind> { [\"x\"] = Kind.B }; string s = \"\"; foreach (var (k, v) in d) s += k + v; return s;", "xB")]
    [InlineData("(int, (string, int)) t = (1, (\"e\", 2)); var (a, inner) = t; var (s, b) = inner; return s + a + b;", "e12")]
    // tuple types at the start of a statement (Parser.IsDeclStart)
    [InlineData("(int A, string B) t = (1, \"x\"); return t.B + t.A;", "x1")]
    [InlineData("(int, string)[] a = { (1, \"y\") }; return a[0].Item2;", "y")]
    [InlineData("int x = 3; (x) = 4; return x.ToString();", "4")]
    public void Forms(string code, string expected) => Assert.Equal(expected, SlimScript.Run(U + code)!.ToString());

    [Fact]
    public void DeconstructMethodIsNotSupported()
    {
        var e = Assert.Throws<SlimCsException>(() => SlimScript.Run(U + "class P { public int X; public void Deconstruct(out int x, out int y) { x = X; y = 0; } } var (p, q) = new P(); return p;"));
        Assert.Contains("分解できません", e.Message);
    }
}
