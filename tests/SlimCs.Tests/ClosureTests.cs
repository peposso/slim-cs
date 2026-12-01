using SlimCs;
using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using Xunit;

namespace SlimCs.Tests;

/// <summary>C#'s captures (CompilerClosures): scopes, timing, allocation, what a closure keeps alive.</summary>
public class ClosureTests
{
    // top-level scopes: one instance per run, but a block's slots must not go to later variables (two later locals of each kind)
    public static IEnumerable<object[]> TopLevel => new[]
    {
        new object[] { "Func<int> f = null; { int i = 5; f = () => i; } int a = 1; int b = 2; f()", 5 },
        new object[] { "Func<int> f = null; if (true) { int i = 5; f = () => i; } int a = 1; int b = 2; f()", 5 },
        new object[] { "Func<int> f = null; if (false) { } else { int i = 5; f = () => i; } int a = 1; int b = 2; f()", 5 },
        new object[] { "Func<int> f = null; try { int i = 5; f = () => i; } finally { } int a = 1; int b = 2; f()", 5 },
        new object[] { "Func<int> f = null; try { throw new Exception(); } catch (Exception) { int i = 5; f = () => i; } int a = 1; int b = 2; f()", 5 },
        new object[] { "Func<int> f = null; switch (1) { case 1: int i = 5; f = () => i; break; } int a = 1; int b = 2; f()", 5 },
        new object[] { "Func<int> f = null; for (int i = 0; i < 3; f ??= () => i, i++) { } int a = 1; int b = 2; f()", 3 },
        new object[] { "Func<int> f = null; for (int i = 0; i < 3 && (f ??= () => i) != null; i++) { } int a = 1; int b = 2; f()", 3 },
        new object[] { "Func<int> f = null; { int i = 5; f = () => i++; } int a = 1; int b = 2; f(); f() * 10 + f()", 67 },
        new object[] { "Func<string> f = null; { string s = \"keep\"; f = () => s; } string t = \"other\"; string u = \"x\"; f() == \"keep\" ? 1 : 0", 1 },
    };

    [Theory, MemberData(nameof(TopLevel))]
    public void TopLevelScopesKeepCapturedValues(string src, int expected)
    {
        Assert.Equal(expected, SlimScript.Run(src));
        var p = new SlimScript().Parse(src);
        Assert.Equal(expected, p.Run());
        Assert.Equal(expected, p.Run()); // the frame again
        Assert.Equal(expected, SlimScript.Compile<int, int>("n", src)(0));
    }

    [Theory]
    // fuzz finds (ClosureFuzzTests): a call-only local called inside an escaping lambda; an inner loop's last Env left open
    // while the outer loop's next pass used its slots for temps
    [InlineData("var fs = new List<Func<int>>(); int w = 0; while (w < 2) { int v = w * 10; w++; for (int i = 0; i < 2; i++) { Func<int> g = () => i + v; fs.Add(() => g()); } } fs[0]() * 1000 + fs[1]() * 100 + fs[2]() * 10 + fs[3]() - 2200", 132)]
    [InlineData("var fs = new List<Func<int>>(); int d = 0; do { int v2 = d + 63; d++; int v3 = 48 - v2 * 2 - v2; foreach (var e in new[] { v2 + v2, v3 * 2 - v3 - 2 }) { Func<int> g = () => e; fs.Add(() => g()); } foreach (var x in new[] { 1 }) { } } while (d < 3); fs[1]() * 10000 + fs[3]()", -1430146)]
    [InlineData("int F(List<Func<int>> fs, int k) { int t = k * 3 + 1; for (int i = 0; i < 3; i++) { int j = i + k; fs.Add(() => j); if (i == 1) return t; } return -1; } var l = new List<Func<int>>(); F(l, 1); F(l, 10); l[0]() * 1000 + l[1]() * 100 + l[2]() * 10 + l[3]()", 1311)]
    // an exception left the inner loop (its Env open): the catch closes it before the outer loop's next pass
    [InlineData("var fs = new List<Func<int>>(); int d = 0; do { int v2 = d + 63; d++; int v3 = 48 - v2 * 2 - v2; try { foreach (var e in new[] { v2 + v2, v3 * 2 - v3 - 2 }) { Func<int> g = () => e; fs.Add(() => g()); if (e < 0) throw new Exception(); } } catch (Exception) { } } while (d < 3); fs[1]() * 10000 + fs[3]()", -1430146)]
    // combined delegates (+=) called from the script: all of them, not only the last (CallL ran the last one's lambda)
    [InlineData("Action all = null; int t = 0; all += () => t += 1; all += () => t += 10; all(); t", 11)]
    [InlineData("int F() { Action all = null; int t = 0; all += () => t += 1; all += () => t += 10; all(); return t; } F()", 11)]
    [InlineData("Action all = null; int total = 0; foreach (var k in new[] { 1, 2, 3 }) { int sq = k * k; all += () => total += sq; } all(); total", 14)]
    // scopes: constructor, property getter; captures: this, a script struct, Nullable, long / double / bool / char
    [InlineData("class C { public Func<int> F; public C(int k) { int m = k * 2; F = () => m + k; } } var a = new C(1); var b = new C(2); a.F() * 10 + b.F()", 36)]
    [InlineData("class C { int _v; public C(int v) { _v = v; } public Func<int> G { get { int w = _v; return () => w; } } } var g1 = new C(3).G; var g2 = new C(4).G; g1() * 10 + g2()", 34)]
    [InlineData("class C { public int V; public Func<int> Get() => () => V; } var c = new C { V = 1 }; var f = c.Get(); c.V = 7; f()", 7)]
    [InlineData("struct P { public int X; } Func<int> Make(int x) { var p = new P { X = x }; return () => p.X; } Make(3)() * 10 + Make(4)()", 34)]
    [InlineData("struct P { public int X; } Func<int> M() { var p = new P { X = 1 }; Action inc = () => p.X++; var keep = new List<Action> { inc }; keep[0](); keep[0](); return () => p.X; } M()()", 3)]
    [InlineData("Func<int> Make(int? n) { int? v = n; return () => v ?? -1; } Make(null)() * 10 + Make(5)()", -5)]
    [InlineData("Func<string> Make(long l, double d, bool b, char c) => () => l + \",\" + d + \",\" + b + \",\" + c; Make(1L << 40, 2.5, true, 'x')() == \"1099511627776,2.5,True,x\" ? 1 : 0", 1)]
    // a closure that calls another; closures kept in script objects' fields and in an event
    [InlineData("Func<int> A(int k) { int c = k; return () => ++c; } Func<int> B(Func<int> a) { int m = 10; return () => a() * m; } var a1 = A(1); var b1 = B(a1); var a2 = A(5); b1() + b1() + a2()", 56)]
    [InlineData("class Holder { public Func<int> F; } var hs = new List<Holder>(); for (int i = 0; i < 3; i++) { int j = i * i; hs.Add(new Holder { F = () => j }); } hs[0].F() * 100 + hs[1].F() * 10 + hs[2].F()", 14)]
    [InlineData("class Btn { public event Action Click; public void Fire() { Click?.Invoke(); } } var b = new Btn(); int total = 0; foreach (var k in new[] { 1, 2, 3 }) { int sq = k * k; b.Click += () => total += sq; } b.Fire(); total", 14)]
    [InlineData("var fs = new List<Func<int>>(); int k = 0; while (k < 2) { int j = k * 2 + 2; fs.Add(() => j); k++; } fs[0]() * 10 + fs[1]()", 24)]
    [InlineData("var fs = new List<Func<int>>(); int k = 0; do { int j = k + 1; fs.Add(() => j); k++; } while (k < 2); fs[0]() * 10 + fs[1]()", 12)]
    [InlineData("var fs = new List<Func<int>>(); for (int i = 0; i < 3; i++) fs.Add(() => i); fs[0]() * 100 + fs[1]() * 10 + fs[2]()", 333)]
    [InlineData("var fs = new List<Func<int>>(); foreach (var i in new[] { 1, 2, 3 }) fs.Add(() => i); fs[0]() * 100 + fs[1]() * 10 + fs[2]()", 123)]
    [InlineData("Func<int> Make(int x) => () => x; Make(1)() * 10 + Make(2)()", 12)]
    [InlineData("Func<int> Make() { int c = 0; return () => ++c; } var a = Make(); var b = Make(); a(); a(); b(); a() * 10 + b()", 32)]
    [InlineData("int Shared() { int v = 1; Action inc = () => v *= 10; var keep = new List<Action> { inc }; v += 1; keep[0](); return v; } Shared()", 20)]
    // a closure that throws can be called again; the maker's catch sees its exception
    [InlineData("Func<int> Make() { int c = 0; return () => { c++; if (c == 1) throw new Exception(); return c; }; } var f = Make(); int r = 0; try { f(); } catch (Exception) { r = 100; } r + f()", 102)]
    // recursion: each call returns its own closure
    [InlineData("Func<int> Rec(int n) { if (n == 0) return () => 0; var inner = Rec(n - 1); return () => n * 10 + inner(); } Rec(3)()", 60)]
    // deferred LINQ keeps the delegate: a closure per call
    [InlineData("using System.Linq; IEnumerable<int> Above(int[] xs, int k) => xs.Where(x => x > k); var a = Above(new[] { 1, 5, 9 }, 4); var b = Above(new[] { 1, 5, 9 }, 6); a.Count() * 10 + b.Count()", 21)]
    public void Semantics(string src, int expected)
    {
        Assert.Equal(expected, SlimScript.Run(src));
        Assert.Equal(expected, SlimScript.Compile<int, int>("n", src)(0));
    }

    [Fact]
    public void ClosuresAfterTheRun()
    {
        var p = new SlimScript().Parse("Func<int> Counter(int start) { int c = start; return () => c++; }");
        p.Run();
        var counter = p.Evaluate<Func<int, Func<int>>>("Counter")!;
        var a = counter(10); var b = counter(20);
        a(); b(); a();
        p.Run(); // another run of the program
        Assert.Equal(12, a());
        Assert.Equal(21, b());
    }

    [Fact]
    public void FirstClosureFrameIsCollectable()
    {
        var f = SlimScript.Compile<object, Func<int>>("o", "Func<int> Make(object x) => () => x.GetHashCode(); Make(o)");
        var weak = MakeClosureAndDrop(f);
        var second = f(new object());
        second();
        for (int i = 0; i < 3; i++) { GC.Collect(); GC.WaitForPendingFinalizers(); }
        Assert.False(weak.TryGetTarget(out _));
        GC.KeepAlive(second);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static WeakReference<object> MakeClosureAndDrop(Func<object, Func<int>> f)
    {
        var big = new byte[10 * 1024 * 1024];
        f(big)();
        return new WeakReference<object>(big);
    }

    [Fact]
    public void OlderClosureCallAllocatesNothing()
    {
        var p = new SlimScript().Parse("Func<int> F(int n) { int k = n; return () => k++; }");
        p.Run();
        var fn = p.Evaluate<Func<int, Func<int>>>("F")!;
        var g = fn(1); var h = fn(2);
        g(); h();
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 1000; i++) g();
        long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.Equal(1002, g());
        Assert.Equal(0, bytes);
    }

    [Fact]
    public void CallOnlyLocalIsNoClosure()
    {
        // g is only called: no closure for it beside the one returned
        var p = new SlimScript().Parse("Func<int> F(int k) { int s = k; Func<int, int> g = x => x + k; s = g(s); return () => s; } int Run() { int t = 0; for (int i = 0; i < 1000; i++) t += F(i)(); return t; }");
        p.Run();
        var run = p.Evaluate<Func<int>>("Run")!;
        run();
        long before = GC.GetAllocatedBytesForCurrentThread();
        int r = run();
        long per = (GC.GetAllocatedBytesForCurrentThread() - before) / 1000;
        Assert.Equal(999000, r);
        Assert.True(per <= 256, per + " bytes per call");
    }

    [Fact]
    public void NonEscapingLambdasAllocateNothing()
    {
        var p = new SlimScript().Parse("using System.Linq; int F(List<int> xs, int k) { int s = 0; xs.ForEach(x => s += x * k); Func<int, int> g = x => x + k; return s + (xs.Exists(x => x == k) ? 100 : 0) + g(1); }");
        p.Run();
        var f = p.Evaluate<Func<List<int>, int, int>>("F")!;
        var xs = new List<int> { 1, 2, 3 };
        f(xs, 2);
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 100; i++) f(xs, 2);
        long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.Equal(12 + 100 + 3, f(xs, 2));
        Assert.Equal(0, bytes);
    }
    [Fact]
    public void ClosuresWithGlobals()
    {
        var e = new SlimScript();
        e.SetGlobal("bonus", 100);
        var p = e.Parse("Func<int> Make(int k) { int c = k; return () => c++ + bonus; } var a = Make(1); var b = Make(5); a(); a() * 1000 + b()");
        Assert.Equal(102 * 1000 + 105, p.Run());
    }

    [Theory]
    [InlineData(12)]
    [InlineData(20)]
    public void DeepNesting(int depth)
    {
        // () => { int a1 = 1; return (() => { int a2 = 2; ... return () => a1 + a2 + ... ; })(); } as nested closures returned out
        var sb = new System.Text.StringBuilder("Func<int> Make() { int a0 = 0; ");
        for (int i = 1; i <= depth; i++) sb.Append($"Func<Func<int>> m{i} = () => {{ int a{i} = {i}; ");
        sb.Append("return () => a0");
        for (int i = 1; i <= depth; i++) sb.Append($" + a{i}");
        sb.Append(';');
        for (int i = depth; i >= 1; i--) sb.Append(i == depth ? " };" : $" return m{i + 1}(); }};");
        sb.Append(" return m1(); } var f = Make(); var g = Make(); f() + g()");
        Assert.Equal(depth * (depth + 1), SlimScript.Run(sb.ToString()));
    }
}
