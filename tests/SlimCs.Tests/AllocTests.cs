using System;
using System.Collections.Generic;
using SlimCs;
using Xunit;
using Xunit.Abstractions;

namespace SlimCs.Tests;

/// <summary>Bytes allocated per call after warm-up (docs/PERF_NOTES.md (GC)). Upper bounds: a regression shows as a failure.</summary>
public class AllocTests
{
    readonly ITestOutputHelper _out;
    public AllocTests(ITestOutputHelper o) => _out = o;

    long PerCall(string name, Action run)
    {
        run(); run();
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 10; i++) run();
        long b = (GC.GetAllocatedBytesForCurrentThread() - before) / 10;
        _out.WriteLine($"{name}: {b} B");
        return b;
    }

    [Fact]
    public void ForeachCollectionsReuseTheEnumeratorBox()
    {
        var list = new List<int> { 1, 2, 3 };
        var dict = new Dictionary<int, int> { [1] = 2, [3] = 4 };
        var set = new HashSet<int> { 5, 6 };
        var fl = SlimScript.Compile<List<int>, int>("l", "int s = 0; foreach (var x in l) s += x; s");
        var fd = SlimScript.Compile<Dictionary<int, int>, int>("d", "int s = 0; foreach (var kv in d) s += kv.Value; s");
        var fs = SlimScript.Compile<HashSet<int>, int>("h", "int s = 0; foreach (var x in h) s += x; s");
        Assert.Equal(0, PerCall("foreach List", () => fl(list)));
        Assert.Equal(0, PerCall("foreach Dictionary", () => fd(dict)));
        Assert.Equal(0, PerCall("foreach HashSet", () => fs(set)));
    }

    [Fact]
    public void NestedForeachOverTheSameList()
    {
        // the inner loop finds the box in use (the outer loop's) and boxes its own; the results stay right
        var list = new List<int> { 1, 2, 3 };
        var f = SlimScript.Compile<List<int>, int>("l", "int s = 0; foreach (var a in l) foreach (var b in l) s += a * 10 + b; foreach (var c in l) { if (c == 2) break; s += 1000; } s");
        Assert.Equal(1000 + 3 * 60 + 3 * 6, f(list));
        Assert.Equal(1000 + 3 * 60 + 3 * 6, f(list));
        Assert.True(PerCall("nested foreach", () => f(list)) <= 48);
    }

    [Fact]
    public void FunctionReadingOuterVariableReusesTheFrame()
    {
        // only direct calls of G: no delegate outlives the run, so the frame is reused (P1-1)
        var f = SlimScript.Compile<int, int>("n", "int k = n; int G(int x) => x + k; int R(int d) => d == 0 ? k : R(d - 1) + 1; int s = 0; for (int i = 0; i < 10; i++) s += G(i); s + R(3)");
        Assert.Equal(45 + 10 * 2 + 2 + 3, f(2));
        Assert.Equal(45 + 10 * 7 + 7 + 3, f(7));
        Assert.Equal(0, PerCall("function reads outer variable", () => f(3)));
    }

    // a delegate that escapes keeps the variables of its own run (a frame per run, as before)
    [Theory]
    [InlineData("int k = n; int G(int x) => x + k; Func<int, int> h = G; h")]                          // function as a value
    [InlineData("int k = n; int G(int x) => x + k; Func<int, int> h = x => G(x); h")]                  // a lambda that calls it
    [InlineData("int k = n; int G(int x) => x + k; var l = new List<Func<int, int>>(); l.Add(G); l[0]")] // passed to the host
    [InlineData("int k = n; Func<int, int> h = x => x + k; h")]                                         // a capturing lambda
    [InlineData("int k = n; Func<int, int> g = x => x + k; Func<int, int> h = g; h")]                  // the variable copied
    [InlineData("int k = n; Func<int, int> g = x => x + k; var l = new List<Func<int, int>>(); l.Add(g); l[0]")] // the variable to the host
    [InlineData("int k = n; Func<int, int> g = x => x + k; Func<int, int> w = y => g(y); w")]          // a lambda that calls it
    [InlineData("int k = n; Func<int, int> g = x => x + k; g = y => y + k; g")]                        // assigned again, then returned
    public void EscapingDelegatesKeepTheirRun(string src)
    {
        var f = SlimScript.Compile<int, Func<int, int>>("n", "using System; using System.Collections.Generic; " + src);
        var h1 = f(100);
        var h2 = f(200);
        Assert.Equal(101, h1(1));
        Assert.Equal(201, h2(1));
    }

    [Fact]
    public void LambdaVariableOnlyCalledReusesTheFrame()
    {
        // g is only called: the lambda cannot outlive the run (P1-1, second step)
        var f = SlimScript.Compile<int, int>("n", "int k = n; Func<int, int> g = x => x + k; int s = 0; for (int i = 0; i < 100; i++) s += g(i); s");
        Assert.Equal(4950 + 300, f(3));
        Assert.Equal(4950 + 500, f(5));
        Assert.Equal(0, PerCall("lambda variable only called", () => f(3)));
    }

    [Fact]
    public void ReentrantRunsReuseSpareFrames()
    {
        // script -> host callback -> the same script, 10 deep: each level needs its own frame; they come from the spares (P1-2)
        Func<Func<int, int>, int, int> f = null!;
        f = SlimScript.Compile<Func<int, int>, int, int>("cb", "n", "int a = n * 2; int r = n == 0 ? 0 : n + cb(n - 1); r + a - n * 2");
        Func<int, int> cb = null!;
        cb = n => f(cb, n);
        Assert.Equal(55, f(cb, 10));
        Assert.Equal(55, f(cb, 10));
        // an exception on the way down leaves the frames in a usable state
        Func<int, int> bad = null!;
        bad = n => n == 3 ? throw new InvalidOperationException() : f(bad, n);
        Assert.Throws<InvalidOperationException>(() => f(bad, 6));
        Assert.Equal(55, f(cb, 10));
        Assert.Equal(0, PerCall("re-entrant x10", () => f(cb, 10)));
    }

    [Fact]
    public void SmallNumberAndCharStrings()
    {
        // ToStrI32 / ToStrChar of small values come from a cache (P2-3); "" + x is x itself
        var f = SlimScript.Compile<int, int>("n", "int c = 0; for (int i = -128; i < 256; i++) { string t = \"\" + i; string u = \"\" + (char)(i & 255); c += t.Length + u.Length; } c");
        int expect = 0; for (int i = -128; i < 256; i++) expect += i.ToString(System.Globalization.CultureInfo.InvariantCulture).Length + 1;
        Assert.Equal(expect, f(0));
        Assert.Equal(0, PerCall("small number / char strings", () => f(0)));
        Assert.Equal("-129|256|Ā", SlimScript.Run("\"\" + (-129) + \"|\" + 256 + \"|\" + (char)256"));
    }

    [Fact]
    public void StructWithStructFieldRenewedInPlace()
    {
        // a struct variable re-made in a loop: its box and the boxes of its struct fields are reused (Renew, P2-1)
        var f = SlimScript.Compile<int, int>("n", "struct P { public int X; public string S; } struct Q { public P A; public P B; public int K; } int c = 0; for (int i = 0; i < n; i++) { var q = new Q(); q.A.X = i; q.B.S = \"s\"; c += q.A.X + q.B.S.Length + q.K; } c");
        Assert.Equal(45 + 10, f(10));
        Assert.Equal(0, PerCall("struct renew", () => f(10)));
    }

    [Fact]
    public void CapturingLambdaToTheHostStillGetsAFrame()
    {
        var list = new List<int> { 1, 2, 3, 4 };
        var f = SlimScript.Compile<List<int>, int, int>("l", "k", "using System.Linq; l.Count(x => x > k)");
        Assert.Equal(2, f(list, 2));
        Assert.Equal(1, f(list, 3));
    }

    /// <summary>
    /// Compiling SafeStbImageSharp (the bench Stb script) allocates under a budget: a closure made on every Bind call, a reflection
    /// array per lookup or a copied scope set shows up as megabytes here (docs/PERF_NOTES.md: compile allocations by type).
    /// </summary>
    [Fact]
    public void CompileStaysUnderBudget()
    {
        var dir = System.IO.Path.Combine(System.AppContext.BaseDirectory, "Projects", "SafeStbImageSharp");
        var files = new List<string>(System.IO.Directory.GetFiles(dir, "*.cs"));
        files.Sort(System.StringComparer.Ordinal);
        var sb = new System.Text.StringBuilder();
        foreach (var f in files) sb.Append(System.IO.File.ReadAllText(f)).Append('\n');
        string src = sb + System.IO.File.ReadAllText(System.IO.Path.Combine(dir, "driver.txt"));
        SlimScript.Compile<int, long>("n", src); // warm up (type caches, extension index)
        long a0 = GC.GetAllocatedBytesForCurrentThread();
        SlimScript.Compile<int, long>("n", src);
        long kb = (GC.GetAllocatedBytesForCurrentThread() - a0) / 1024;
        _out.WriteLine($"compile: {kb} KB");
        // SLIMCS_VERIFY_REUSE compiles twice to compare: its own budget
        int budget = System.Environment.GetEnvironmentVariable("SLIMCS_VERIFY_REUSE") == "1" ? 40 : 27;
        Assert.True(kb < budget * 1024, $"compiling Stb allocated {kb} KB (budget {budget} MB; 23 MB when this was last set)");
    }
}
