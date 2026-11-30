using System;
using System.Collections.Generic;
using SlimCs;

namespace SlimCs.Tests;

public class GenericTypeTests
{
    const string U = "using System.Collections.Generic; ";

    [Theory]
    [InlineData("var l = new List<int>(); l.Add(3); l.Add(4); l[0] + l[1] * 10 + l.Count * 100", 243)]
    [InlineData("List<int> l = new List<int>(); for (int i = 0; i < 5; i++) l.Add(i); int s = 0; foreach (int x in l) s += x; s", 10)]
    [InlineData("var d = new Dictionary<string, int>(); d[\"a\"] = 1; d[\"b\"] = 2; d[\"a\"] + d[\"b\"] * 10 + d.Count * 100", 221)]
    [InlineData("var d = new Dictionary<string, int>(); d[\"k\"] = 5; d.TryGetValue(\"k\", out int v) ? v : -1", 5)]
    [InlineData("var ll = new List<List<int>>(); ll.Add(new List<int>()); ll[0].Add(7); ll[0][0]", 7)]
    [InlineData("var a = new List<int>[2]; a[1] = new List<int>(); a[1].Add(9); a[1][0]", 9)]
    [InlineData("var l = new List<int>(); l.Add(5); l.Add(1); l.Add(3); l.Sort(); l[0] * 100 + l[1] * 10 + l[2]", 135)]
    public void Collections(string src, int expected) => Assert.Equal(expected, SlimScript.Run(U + src));

    [Theory]
    [InlineData("Func<int, int> f = x => x * 2; f(21)", 42)]
    [InlineData("Func<int, int, int> add = (a, b) => a + b; add(40, 2)", 42)]
    [InlineData("int n = 0; Action<int> inc = d => n += d; inc(3); inc(4); n", 7)]
    [InlineData("Func<int, int> f = x => x; f = x => x + 100; f(1)", 101)]
    [InlineData("Func<int, bool> even = x => (x & 1) == 0; var l = new List<int>(); l.Add(1); l.Add(2); l.Add(4); l.FindAll(x => even(x)).Count", 2)]
    [InlineData("Func<Func<int, int>, int> apply = g => g(5); apply(x => x * x)", 25)]
    [InlineData("var l = new List<string>(); l.Add(\"bb\"); l.Add(\"a\"); l.Sort((p, q) => p.Length - q.Length); l[0].Length", 1)]
    public void DelegateLocals(string src, int expected) => Assert.Equal(expected, SlimScript.Run(U + src));

    [Fact]
    public void ResultAndOutDecl()
    {
        var mk = SlimScript.Compile<int, Func<int, int>>("k", "x => x * k");
        Assert.Equal(12, mk(3)(4));
        Assert.Equal(3, SlimScript.Run(U + "var d = new Dictionary<int, List<int>>(); d[1] = new List<int>(); d[1].Add(3); d.TryGetValue(1, out List<int> l) ? l[0] : 0"));
    }

    [Fact]
    public void ComparisonsStillParse()
    {
        Assert.Equal(true, SlimScript.Run("int a = 1, b = 2; a < b"));
        Assert.Equal(1, SlimScript.Run("int a = 1, b = 2, c = 3; a < b && b > a ? 1 : 0"));
        Assert.Equal(8, SlimScript.Run("int a = 1; a << 3"));
        Assert.Equal(2, SlimScript.Run("int a = 16; a >> 3"));
    }

    [Fact]
    public void Errors()
    {
        Assert.Equal(1, SlimScript.Run("var l = new List<int> { 5 }; l.Count"));                              // a default namespace (no using)
        Assert.Throws<SlimCsException>(() => SlimScript.Run(U + "var l = new List<int, int>(); 0"));
        Assert.Throws<SlimCsException>(() => SlimScript.Run(U + "Func<int, int> f = (a, b) => a; 0"));
        Assert.Throws<SlimCsException>(() => SlimScript.Run(U + "List<int> l = new List<string>(); 0"));
        Assert.Equal(7, SlimScript.Run(U + "var kv = new KeyValuePair<int, int>(3, 4); kv.Key + kv.Value")); // managed ctor path
    }
}
