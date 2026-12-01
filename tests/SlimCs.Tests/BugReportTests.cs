using SlimCs;

namespace SlimCs.Tests;

public struct V3
{
    public float X, Y, Z;
    public V3(float x, float y, float z) { X = x; Y = y; Z = z; }
    public static float Distance(V3 a, V3 b)
    {
        float dx = a.X - b.X, dy = a.Y - b.Y, dz = a.Z - b.Z;
        return MathF.Sqrt(dx * dx + dy * dy + dz * dz);
    }
}

public struct D3
{
    public double X, Y, Z;
    public D3(double x, double y, double z) { X = x; Y = y; Z = z; }
    public static double Distance(D3 a, D3 b) => Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y) + (a.Z - b.Z) * (a.Z - b.Z));
}

public sealed class TrackedEnum : IEnumerable<int>
{
    public bool Disposed;
    public IEnumerator<int> GetEnumerator() { try { yield return 1; yield return 2; } finally { Disposed = true; } }
    System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
}

[Collection("bindings")] // Vector3DistanceNoAlloc sets SlimBindings.UseGeneratedWrappers
public class BugReportTests
{
    [Fact]
    public void NestedClosureCapturesPerCall()
    {
        Assert.Equal(12, SlimScript.Run("Func<int, Func<int>> mk = x => () => x; var a = mk(1); var b = mk(2); a() * 10 + b()"));
    }

    // C#'s answers (checked against csc)
    [Theory]
    // a counter per call, shared by its two lambdas, outliving the call
    [InlineData("(Action, Func<int>) Counter() { int n = 0; return (() => n++, () => n); } var (i1, g1) = Counter(); var (i2, g2) = Counter(); i1(); i1(); i2(); g1() * 10 + g2()", 21)]
    // the maker sees the lambda's changes, and the lambda the maker's
    [InlineData("int F() { int n = 1; Action a = () => n *= 10; a(); n += 2; a(); return n; } F()", 120)]
    [InlineData("Func<int> F(int x) { Func<int> r = () => x; x = 5; return r; } F(1)()", 5)]
    // for: one variable per loop (C#: every lambda sees the last value); foreach: one per iteration
    [InlineData("var fs = new List<Func<int>>(); for (int i = 0; i < 3; i++) fs.Add(() => i); fs[0]() * 100 + fs[1]() * 10 + fs[2]()", 333)]
    [InlineData("var fs = new List<Func<int>>(); foreach (var i in new[] { 1, 2, 3 }) fs.Add(() => i); fs[0]() * 100 + fs[1]() * 10 + fs[2]()", 123)]
    // per iteration, changed after the lambda was made
    [InlineData("var fs = new List<Func<int>>(); for (int i = 0; i < 2; i++) { int j = i; fs.Add(() => j); j += 10; } fs[0]() * 100 + fs[1]()", 1011)]
    // in a function's loop, calling the closures while the loop runs and after
    [InlineData("int F() { var fs = new List<Func<int>>(); int s = 0; foreach (var v in new[] { 1, 2, 3 }) { fs.Add(() => v); s += fs[0](); } return s * 100 + fs[0]() + fs[1]() + fs[2](); } F()", 306)]
    // a local function as a value
    [InlineData("Func<int> Mk(int x) { int Get() => x * 2; return Get; } var a = Mk(1); var b = Mk(2); a() * 10 + b()", 24)]
    // three levels
    [InlineData("Func<int, Func<int, Func<int>>> mk = a => b => () => a * 10 + b; var f = mk(1)(2); var g = mk(3)(4); f() * 100 + g()", 1234)]
    // recursion with closures
    [InlineData("List<Func<int>> fs = new List<Func<int>>(); void R(int d) { fs.Add(() => d); if (d < 3) R(d + 1); } R(1); fs[0]() * 100 + fs[1]() * 10 + fs[2]()", 123)]
    // a class method's parameters and `this`, a while loop, an exception out of a swapped closure, the closure calling itself
    [InlineData("class C { public int K; public Func<int> M(int x) => () => K * 10 + x; } var c = new C { K = 1 }; var a = c.M(2); var b = new C { K = 3 }.M(4); a() * 100 + b()", 1234)]
    [InlineData("var fs = new List<Func<int>>(); int i = 0; while (i < 3) { int k = i * 2; fs.Add(() => k); i++; } fs[0]() * 100 + fs[1]() * 10 + fs[2]()", 24)]
    [InlineData("Func<int> Mk(int x) => () => x > 1 ? throw new Exception(\"x\") : x; var a = Mk(1); var b = Mk(2); int r = 0; try { b(); } catch (Exception) { r = 7; } a() * 10 + r", 17)]
    [InlineData("Func<int, int> Mk(int x) { Func<int, int> f = null; f = n => n <= 0 ? x : f(n - 1) + 1; return f; } var a = Mk(10); var b = Mk(20); a(3) * 100 + b(2)", 1322)]
    // lambdas that cannot outlive the call (no closure) and lazy LINQ that keeps them (a closure each)
    [InlineData("int F(List<int> xs, int k) { int s = 0; xs.ForEach(x => s += x * k); return s + xs.Count(x => x > k); } var l = new List<int> { 1, 2, 3 }; F(l, 1) * 100 + F(l, 2)", 813)]
    [InlineData("var xs = new[] { 1, 2, 3, 4 }; IEnumerable<int> Q(int k) => xs.Where(x => x > k); var a = Q(1); var b = Q(3); a.Count() * 10 + b.Count()", 31)]
    [InlineData("int F(int k) { int s = 0; Action add = () => s += k; add(); add(); return s; } F(2) * 10 + F(3)", 46)]
    [InlineData("int F(int k) { Func<int> g = () => k; Func<int> h = g; k++; return h(); } F(1) * 10 + F(5)", 26)]
    public void CSharpCaptures(string src, int expected) => Assert.Equal(expected, SlimScript.Run(src));

    [Fact]
    public void ClosuresFromHostAfterRuns()
    {
        var mk = SlimScript.Compile<int, Func<int>>("x", "Func<int> Mk(int v) { int w = v * 2; return () => w + 1; } var f = Mk(x); var g = Mk(x + 1); f() * 100 + g() > 0 ? f : g");
        var a = mk(1); var b = mk(5);
        Assert.Equal(3, a());
        Assert.Equal(11, b());
        var counters = SlimScript.Compile<int, Func<int>>("x", "Func<int> C(int s) { int n = s; return () => ++n; } C(x)");
        var c1 = counters(10); var c2 = counters(20);
        c1(); c1();
        Assert.Equal(13, c1());
        Assert.Equal(21, c2());
    }

    [Theory]
    [InlineData("Func<int> Mk(int x) => () => x; var a = Mk(1); var b = Mk(2); a() * 10 + b()")]
    [InlineData("Func<int> Mk(int x) { int y = x; return () => y; } var a = Mk(1); var b = Mk(2); a() * 10 + b()")]
    [InlineData("var fs = new List<Func<int>>(); for (int i = 1; i <= 2; i++) { int j = i; fs.Add(() => j); } fs[0]() * 10 + fs[1]()")]
    [InlineData("var fs = new List<Func<int>>(); foreach (var i in new[] { 1, 2 }) fs.Add(() => i); fs[0]() * 10 + fs[1]()")]
    [InlineData("Func<int, Func<int>> mk = x => { int s = 0; new List<int> { x }.ForEach(v => s += v); return () => s; }; var a = mk(1); var b = mk(2); a() * 10 + b()")]
    public void ClosureShapes(string src) => Assert.Equal(12, SlimScript.Run(src));

    [Fact]
    public void ForeachDisposesOnException()
    {
        var t = new TrackedEnum();
        var f = SlimScript.Compile<TrackedEnum, int>("t", "try { foreach (var i in t) throw new Exception(\"x\"); } catch (Exception) { } 0");
        f(t);
        Assert.True(t.Disposed);
        var t2 = new TrackedEnum();
        var g = SlimScript.Compile<TrackedEnum, int>("t", "foreach (var i in t) throw new Exception(\"x\"); 0");
        Assert.ThrowsAny<Exception>(() => g(t2));
        Assert.True(t2.Disposed);
    }

    [Theory]
    [InlineData("void F() => throw new Exception(\"x\"); foreach (var i in t) F(); 0", true)]
    [InlineData("int F(int v) { foreach (var i in t) if (i == v) throw new Exception(\"x\"); return 0; } F(2)", true)]
    [InlineData("foreach (var i in t) new List<int> { 1 }.ForEach(x => throw new Exception(\"x\")); 0", true)]
    [InlineData("foreach (var i in t) { var o = (object)null; o.ToString(); } 0", true)]
    [InlineData("new List<int> { 1 }.ForEach(_ => { foreach (var i in t) { object o = null; var s = \"\" + o.ToString(); } }); 0", true)]
    [InlineData("Action a = () => { foreach (var i in t) { object o = null; var s = \"a\" + o; o.ToString(); } }; a(); 0", true)]
    [InlineData("foreach (var i in (IEnumerable<int>)t) { int z = 0; int y = 1 / z; } 0", true)]
    [InlineData("new List<int> { 1 }.ForEach(_ => { foreach (var i in t) { int.Parse(\"x\"); } }); 0", true)]
    [InlineData("Action a = () => { foreach (var i in t) { int.Parse(\"x\"); } }; a(); 0", true)]
    public void ForeachDisposesOnExceptionShapes(string body, bool _)
    {
        var t = new TrackedEnum();
        var f = SlimScript.Compile<TrackedEnum, int>("t", body);
        Assert.ThrowsAny<Exception>(() => f(t));
        Assert.True(t.Disposed);
    }

    [Fact]
    public void ForeachInReturnedLambdaDisposes()
    {
        var t = new TrackedEnum();
        var mk = SlimScript.Compile<TrackedEnum, Action>("t", "Action a = () => { foreach (var i in t) { int.Parse(\"x\"); } }; a");
        var a = mk(t);
        Assert.ThrowsAny<Exception>(() => a());
        Assert.True(t.Disposed);
    }

    [Fact]
    public void ForeachCatchInsideKeepsEnumerating()
    {
        var t = new TrackedEnum();
        var f = SlimScript.Compile<TrackedEnum, int>("t", "int n = 0; foreach (var i in t) { try { throw new Exception(\"x\"); } catch (Exception) { n++; } } n");
        Assert.Equal(2, f(t));
        Assert.True(t.Disposed);
        var t2 = new TrackedEnum();
        var g = SlimScript.Compile<TrackedEnum, int>("t", "int n = 0; try { foreach (var i in t) { n++; if (i == 1) throw new Exception(\"x\"); } } catch (Exception) { n += 10; } n");
        Assert.Equal(11, g(t2));
        Assert.True(t2.Disposed);
    }

    [Fact]
    public void StaticStructCallNoAlloc()
    {
        var f = SlimScript.Compile<V3, V3, float>("p", "d", "using SlimCs.Tests; float s = 0; for (int i = 0; i < 100; i++) s += V3.Distance(p, d); s");
        f(new V3(0, 0, 0), new V3(3, 4, 0));
        long before = GC.GetAllocatedBytesForCurrentThread();
        var r = f(new V3(0, 0, 0), new V3(3, 4, 0));
        long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.Equal(500f, r);
        Assert.Equal(0, bytes);
    }

    [Theory]
    [InlineData("using System.Numerics; var p = new Vector3(0, 0, 0); var d = new Vector3(3, 4, 0); float s = 0; for (int i = 0; i < 100; i++) s += Vector3.Distance(p, d); s")]
    [InlineData("using SlimCs.Tests; var p = new V3(0, 0, 0); var d = new V3(3, 4, 0); float s = 0; for (int i = 0; i < 100; i++) s += V3.Distance(p, d); s")]
    [InlineData("using SlimCs.Tests; var p = new D3(0, 0, 0); var d = new D3(3, 4, 0); double s = 0; for (int i = 0; i < 100; i++) s += D3.Distance(p, d); s")]
    public void TopLevelHostStaticNoAlloc(string src)
    {
        var p = new SlimScript().Parse(src);
        p.Run();
        long before = GC.GetAllocatedBytesForCurrentThread();
        var r = Convert.ToDouble(p.Run());
        long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.Equal(500.0, r);
        Assert.True(bytes <= 24, bytes + " bytes\n" + p.Disassemble());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Vector3DistanceNoAlloc(bool generated)
    {
        SlimBindings.UseGeneratedWrappers = generated;
        try
        {
            var f = SlimScript.Compile<System.Numerics.Vector3, System.Numerics.Vector3, float>("p", "d", "using System.Numerics; float s = 0; for (int i = 0; i < 1000; i++) s += Vector3.Distance(p, d); s");
            var p = System.Numerics.Vector3.Zero; var d = new System.Numerics.Vector3(3, 4, 0);
            f(p, d);
            long before = GC.GetAllocatedBytesForCurrentThread();
            f(p, d);
            long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
            Assert.True(bytes == 0, bytes + " bytes\n" + new SlimScript().Parse("using System.Numerics; var p = Vector3.Zero; var d = Vector3.One; Vector3.Distance(p, d)").Disassemble());
        }
        finally { SlimBindings.UseGeneratedWrappers = true; }
    }

    [Theory]
    [InlineData("struct V3 { public float X, Y, Z; public V3(float x, float y, float z) { X = x; Y = y; Z = z; } public static float Distance(V3 a, V3 b) { float dx = a.X - b.X, dy = a.Y - b.Y, dz = a.Z - b.Z; return MathF.Sqrt(dx * dx + dy * dy + dz * dz); } }")]
    [InlineData("class V3 { public float X, Y, Z; public V3(float x, float y, float z) { X = x; Y = y; Z = z; } public static float Distance(V3 a, V3 b) { float dx = a.X - b.X, dy = a.Y - b.Y, dz = a.Z - b.Z; return MathF.Sqrt(dx * dx + dy * dy + dz * dz); } }")]
    public void ScriptStaticCallNoAlloc(string decl)
    {
        var p = new SlimScript().Parse(decl + " var p = new V3(0, 0, 0); var d = new V3(3, 4, 0); float Run() { float s = 0; for (int i = 0; i < 100; i++) s += V3.Distance(p, d); return s; }");
        p.Run();
        var run = p.Evaluate<Func<float>>("Run");
        run();
        long before = GC.GetAllocatedBytesForCurrentThread();
        var r = run();
        long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.Equal(500f, r);
        Assert.Equal(0, bytes);
    }
    [Fact]
    public void ClosureAllocation()
    {
        // one escaping closure per call: the Env of the call, the Lam, the delegate (no Env[] for a single scope)
        var p = new SlimScript().Parse("Func<int> Make(int s) { return () => s++; } int Run() { int t = 0; for (int i = 0; i < 1000; i++) t += Make(i)(); return t; }");
        p.Run();
        var run = p.Evaluate<Func<int>>("Run");
        run();
        long before = GC.GetAllocatedBytesForCurrentThread();
        var r = run();
        long per = (GC.GetAllocatedBytesForCurrentThread() - before) / 1000;
        Assert.Equal(499500, r);
        Assert.True(per <= 248, per + " bytes per closure");
    }
    [Theory]
    [InlineData("Func<string> Make(int k) { double a = k, b = 1, c = 2, d = 3, e = 4; string x = \"x\" + k, y = \"y\", z = \"z\"; return () => { a += 10; return x + y + z + (a + b + c + d + e); }; } var f = Make(1); var g = Make(2); f(); g(); return f() + \",\" + g();", "x1yz31,x2yz32")]
    [InlineData("Func<string> Make(int k) { double a = k, b = 1, c = 2, d = 3, e = 4; return () => { a += 10; return \"\" + (a + b + c + d + e); }; } var f = Make(1); var g = Make(2); f(); g(); return f() + \",\" + g();", "31,32")]
    [InlineData("Func<string> Make(int k) { string x = \"x\" + k, y = \"y\", z = \"z\"; return () => { x += \"!\"; return x + y + z; }; } var f = Make(1); var g = Make(2); f(); g(); return f() + \",\" + g();", "x1!!yz,x2!!yz")]
    public void LargeEnvs(string src, string expected) => Assert.Equal(expected, SlimScript.Run(src));
}
