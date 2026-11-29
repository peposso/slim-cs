using System;
using System.Collections.Generic;
using System.Numerics;
using SlimCs;

namespace SlimCs.Tests;

public static class LamApi
{
    public static int Apply(Func<int, int> f, int x) => f(x);
    public static int Apply2(Func<int, int, int> f, int a, int b) => f(a, b);
    public static float ApplyF(Func<float, float> f, float x) => f(x);
    public static void Repeat(int n, Action<int> a) { for (int i = 0; i < n; i++) a(i); }
    public static void Run(Action a) => a();
    public static string Str(Func<string, string> f) => f("ab");
    public static Vector3 Vec(Func<Vector3, Vector3> f) => f(new Vector3(1, 2, 3));
    public static Func<int, int>? Stored;
    public static void Store(Func<int, int> f) => Stored = f;
    public static int CallStored(int x) => Stored!(x);
    public static int Count(int[] a, Predicate<int> p) { int c = 0; foreach (var x in a) if (p(x)) c++; return c; }
}

public class LambdaTests
{
    const string U = "using SlimCs.Tests; ";

    [Theory]
    [InlineData("LamApi.Apply(x => x * 2, 21)", 42)]
    [InlineData("LamApi.Apply((x) => x + 1, 1)", 2)]
    [InlineData("LamApi.Apply((int x) => x - 1, 1)", 0)]
    [InlineData("LamApi.Apply2((a, b) => a * 10 + b, 4, 2)", 42)]
    [InlineData("LamApi.Apply(x => { if (x > 5) return 1; return -1; }, 9)", 1)]
    [InlineData("LamApi.Apply(x => { int s = 0; for (int i = 0; i < x; i++) s += i; return s; }, 5)", 10)]
    [InlineData("int k = 3; LamApi.Apply(x => x * k, 5)", 15)]                                   // capture
    [InlineData("int sum = 0; LamApi.Repeat(4, i => sum += i); sum", 6)]                          // capture by reference
    [InlineData("int n = 0; LamApi.Run(() => n = 7); n", 7)]
    [InlineData("int n = 0; LamApi.Repeat(3, i => { LamApi.Repeat(2, j => n += i * j); }); n", 3)] // nested
    [InlineData("LamApi.Apply(x => LamApi.Apply(y => x + y, 1), 10)", 11)]                       // nested + capture of outer param
    [InlineData("var a = new int[] { 1, 5, 7, 2 }; int t = 3; LamApi.Count(a, x => x > t)", 2)]
    [InlineData("int s = 0; for (int i = 0; i < 3; i++) s += LamApi.Apply(x => x + i, 10); s", 33)] // cached delegate, live capture
    public void Int(string src, int expected) => Assert.Equal(expected, SlimScript.Run(U + src));

    [Fact]
    public void Types()
    {
        Assert.Equal(2.5f, SlimScript.Run(U + "LamApi.ApplyF(x => x / 2, 5)"));
        Assert.Equal("ab!", SlimScript.Run(U + "LamApi.Str(s => s + \"!\")"));
        Assert.Equal(new Vector3(2, 4, 6), SlimScript.Run(U + "using System.Numerics; LamApi.Vec(v => v * 2)"));
    }

    [Fact]
    public void StoredDelegateOutlivesTheStatement()
    {
        var f = SlimScript.Compile<int, int>("k", "LamApi.Store(x => x * k + 1); int junk = 99; for (int i = 0; i < 10; i++) junk += i; LamApi.CallStored(2)".Insert(0, U));
        Assert.Equal(7, f(3));
        Assert.Equal(16, LamApi.CallStored(5)); // after the script returned: captures read the frame (k = 3 from the last run)
    }

    [Fact]
    public void ListSortAndFind()
    {
        var f = SlimScript.Compile<List<int>, int>("l", "l.Sort((a, b) => b - a); l.FindIndex(x => x == 3)");
        var l = new List<int> { 3, 1, 4, 1, 5 };
        Assert.Equal(2, f(l));
        Assert.Equal(new[] { 5, 4, 3, 1, 1 }, l);
    }

    [Fact]
    public void InvokeDelegateValue()
    {
        var f = SlimScript.Compile<Func<int, int>, int>("g", "g(20) + g(1)");
        Assert.Equal(23, f(x => x + 1));
    }

    [Fact]
    public void NoAllocationAfterFirstCall()
    {
        var f = SlimScript.Compile<int, int>("n", U + "LamApi.Apply(i => i + 1, n)");
        f(10);
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 100; i++) f(10);
        Assert.Equal(before, GC.GetAllocatedBytesForCurrentThread());
    }

    [Fact]
    public void Errors()
    {
        Assert.Equal(2, SlimScript.Run(U + "var f = x => x; f(2)"));    // parameter types inferred from the call
        Assert.Throws<SlimCsException>(() => SlimScript.Run(U + "LamApi.Apply((a, b) => a, 1)"));
        Assert.Throws<SlimCsException>(() => SlimScript.Run(U + "LamApi.Apply((float x) => 1, 1)"));
        Assert.Throws<SlimCsException>(() => SlimScript.Run(U + "LamApi.Apply(x => \"s\", 1)"));
    }
}

/// <summary>Overloads that differ only in what a lambda returns (Enumerable.Sum / Max / Average): the lambda's body decides.</summary>
public class LambdaReturnOverloadTests
{
    const string Pre = "using System.Linq; using System.Collections.Generic; class C { public double R; public C(double r) { R = r; } public double A() => R * R; }\n"
        + "var l = new List<C> { new C(1.5), new C(2) }; var d = new List<double> { 1.5, 2.5 }; var i = new List<int> { 1, 2 };\n";

    [Theory]
    [InlineData("l.Sum(c => c.A())", 6.25)]
    [InlineData("d.Sum(x => x * 2)", 8.0)]
    [InlineData("i.Sum(x => x * 0.5)", 1.5)]
    [InlineData("i.Average(x => x * 1.0)", 1.5)]
    [InlineData("(double)i.Sum(x => x * 2)", 6.0)]
    [InlineData("(double)i.Max(x => (long)x * 10)", 20.0)]
    [InlineData("(double)l.Count(c => c.R > 1.6)", 1.0)]
    public void Picks(string expr, double expected) => Assert.Equal(expected, System.Convert.ToDouble(SlimScript.Run(Pre + expr)));
}
