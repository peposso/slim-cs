using System;
using System.Collections.Generic;
using SlimCs;

namespace SlimCs.Tests;

/// <summary>Host code that calls a script lambda back while it runs (properties, indexers, operators, ToString).</summary>
public class Hook
{
    public static Func<int, int>? F;
    readonly int _n;
    public Hook(int n) => _n = n;
    public int Val => F!(_n);                                   // property getter calls back
    public int this[int i] => F!(i);                            // indexer calls back
    public static int operator +(Hook a, int b) => F!(a._n) + b; // user-defined operator calls back
    public override string ToString() => F!(_n).ToString();     // ToString calls back
    public static int Get(int n) => F!(n);
    public static int Throws(int n) => n == 2 ? throw new InvalidOperationException("x") : n;
}

public class HostTierTests
{
    const string U = "using System; using SlimCs.Tests; ";

    static byte Tier(Delegate d) => (byte)d.Target!.GetType().GetField("HostTier")!.GetValue(d.Target)!;

    [Theory]
    [InlineData("Hook.F = x => x <= 0 ? 0 : new Hook(x - 1).Val + 10; Hook.F(3)", 30)]
    [InlineData("Hook.F = x => x <= 0 ? 0 : new Hook(0)[x - 1] + 10; Hook.F(3)", 30)]
    [InlineData("Hook.F = x => x <= 0 ? 0 : (new Hook(x - 1) + 10); Hook.F(3)", 30)]
    [InlineData("Hook.F = x => x <= 0 ? 0 : (\"\" + new Hook(x - 1)).Length + x; Hook.F(3)", 4)]  // F(n) = len(F(n-1) as text) + n
    [InlineData("Hook.F = x => x <= 0 ? 0 : Hook.Get(x - 1) + x; Hook.F(4)", 10)]
    // in-VM calls (CallL) of a local delegate: the light path there too
    [InlineData("Func<int, int> f = x => x <= 0 ? 0 : new Hook(x - 1).Val + 10; Hook.F = f; f(3)", 30)]
    [InlineData("Func<int, int> f = x => (x & 7) * 2; int s = 0; for (int i = 0; i < 10; i++) s += f(i); s", 58)]
    [InlineData("Func<int, int> f = x => Hook.Throws(x); int r = 0; for (int i = 0; i < 4; i++) { try { r += f(i); } catch { r += 100; } } r", 104)]
    public void CallbacksFromHostCode(string src, int expected) => Assert.Equal(expected, SlimScript.Run(U + src));

    [Fact]
    public void Tiers()
    {
        // pure: arithmetic on parameters and captured locals only
        var pure = SlimScript.Compile<int, Func<int, int>>("k", "Func<int, int> f = x => (x & 7) + k; f");
        Assert.Equal(1, Tier(pure(0)));
        Assert.Equal(13, pure(10)(3));
        // string.Length is a VM instruction (pure); ToUpper() is a host call: tier 2
        var host = SlimScript.Compile<int, Func<string, int>>("k", "Func<string, int> f = s => s.ToUpper().Length + k; f");
        Assert.Equal(2, Tier(host(0)));
        Assert.Equal(5, host(3)("ab"));
        // a script-level call, a try, a nested lambda: the general path
        // (a recursive G: not inlined, so the call stays)
        Assert.Equal(0, Tier(SlimScript.Compile<int, Func<int, int>>("k", "int G(int a) => a <= 0 ? k : G(a - 1); Func<int, int> f = x => G(x); f")(1)));
        Assert.Equal(0, Tier(SlimScript.Compile<int, Func<int, int>>("k", "Func<int, int> f = x => { try { return x / k; } catch { return -1; } }; f")(1)));
        Assert.Equal(0, Tier(SlimScript.Compile<int, Func<int, Func<int>>>("k", "Func<int, Func<int>> f = x => () => x + k; f")(1)));
    }

    [Fact]
    public void ExceptionsLeaveTheLambdaUsable()
    {
        // tier 2: Busy must be cleared when host code throws, or later calls would all take the general path (still right, but slow)
        var f = SlimScript.Compile<int, Func<int, int>>("k", "using SlimCs.Tests; Func<int, int> f = x => Hook.Throws(x) + k; f")(100);
        Assert.Equal(2, Tier(f));
        Assert.Equal(101, f(1));
        Assert.Throws<InvalidOperationException>(() => f(2));
        Assert.Equal(103, f(3));
        // tier 1: a VM-raised exception
        var g = SlimScript.Compile<int[], Func<int, int>>("a", "Func<int, int> f = i => a[i] * 2; f")(new[] { 1, 2 });
        Assert.Equal(1, Tier(g));
        Assert.Throws<IndexOutOfRangeException>(() => g(5));
        Assert.Equal(4, g(1));
        Assert.Equal(new[] { 2, 4 }, Array.ConvertAll(new[] { 0, 1 }, i => g(i)));
    }

    [Fact]
    public void RecursionReusesSavedRegions()
    {
        // saved regions are pooled per function: deep recursion, an exception in the middle of it, then again
        var f = SlimScript.Compile<int, long>("n", U + @"
string Tag(int d) => d.ToString();
long F(int d, int stop) { string t = Tag(d); if (d == stop) throw new InvalidOperationException(t); return d == 0 ? t.Length : F(d - 1, stop) + t.Length; }
long r = 0;
try { r = F(n, n / 2); } catch (InvalidOperationException e) { r = e.Message.Length * 1000; }
return r + F(n, -1);");
        long expect(int n) { long s = 0; for (int d = 0; d <= n; d++) s += d.ToString().Length; return s; }
        Assert.Equal(2000 + expect(20), f(20));
        Assert.Equal(2000 + expect(20), f(20));
        Assert.Equal(2000 + expect(50), f(50)); // a script with try recurses on the native stack: at most 64 deep
    }

    [Fact]
    public void LinqLambdasArePure()
    {
        var f = SlimScript.Compile<List<int>, int>("l", "using System.Linq; l.Where(v => (v & 1) == 0).Select(v => v & 7).Sum()");
        var l = new List<int>(); for (int i = 0; i < 100; i++) l.Add(i);
        int expect = 0; foreach (var x in l) if ((x & 1) == 0) expect += x & 7;
        Assert.Equal(expect, f(l));
    }
}
