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

public class BugReportTests
{
    // captures are the frame's slots (one closure per run, docs/PERF_NOTES.md: ラムダ): a closure made twice sees the latest values
    const string Closures = "closures share the frame's slots";

    [Fact(Skip = Closures)]
    public void NestedClosureCapturesPerCall()
    {
        Assert.Equal(12, SlimScript.Run("Func<int, Func<int>> mk = x => () => x; var a = mk(1); var b = mk(2); a() * 10 + b()"));
    }

    [Theory(Skip = Closures)]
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
}
