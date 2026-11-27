using System.Numerics;
using SlimCs;

[assembly: SlimCsExport(typeof(Vector3))]
[assembly: SlimCsExport(typeof(SlimCs.Tests.Counter))]
[assembly: SlimCsExport(typeof(SlimCs.Tests.Mutable))]
[assembly: SlimCsExport(typeof(System.Math))]

namespace SlimCs.Tests;

static class Startup
{
    // SlimBindings must be filled before any compile (registration is not thread-safe; xUnit runs classes in parallel)
    [System.Runtime.CompilerServices.ModuleInitializer]
    internal static void Init() => SlimCs.Generated.SlimCsBindings.Register();
}

[Collection("bindings")]
public class GeneratedBindingTests
{
    static string Dis(string src) => new SlimScript().Parse(src).Disassemble();

    [Fact]
    public void UsesWrappers()
    {
        var d = Dis("using System.Numerics; var a = new Vector3(1, 2, 3); var b = a + a * 2; b.Length()");
        Assert.Contains("CallW", d);
        Assert.DoesNotContain("CallR", d);
    }

    [Fact]
    public void Results()
    {
        Assert.Equal(new Vector3(3, 6, 9), SlimScript.Run("using System.Numerics; var a = new Vector3(1, 2, 3); a + a * 2"));
        Assert.Equal(3.0, SlimScript.Run("Math.Sqrt(9)"));
        Assert.Equal(2, SlimScript.Run("using SlimCs.Tests; var m = new Mutable(); m.Bump(); m.Bump(); m.X"));
        Assert.Equal(true, SlimScript.Run("using SlimCs.Tests; var m = new Mutable(); m.Flag = true; m.Flag"));
        var f = SlimScript.Compile<Counter, int>("c", "c.Add(3); c.Count += 10; c.Name = \"n\" + c.Count; c.Count");
        var counter = new Counter();
        Assert.Equal(13, f(counter));
        Assert.Equal("n13", counter.Name);
        Assert.Contains("CallW", Dis("using SlimCs.Tests; var c = new Counter(); c.Add(1); c.Count = 2; c.Name"));
    }

    [Fact]
    public void ExactLayout() => Assert.Equal(new Vector3(0, 7, 0), SlimScript.Run("using System.Numerics; var v = Vector3.Zero; v.Y = 7; v"));

    [Fact]
    public void NoAllocationOnStructMath()
    {
        var f = SlimScript.Compile<Vector3, int, Vector3>("v", "n", "var a = v; for (int i = 0; i < n; i++) a = a + v * 0.5f; a");
        f(Vector3.One, 10);
        long before = GC.GetAllocatedBytesForCurrentThread();
        var r = f(Vector3.One, 1000);
        Assert.Equal(before, GC.GetAllocatedBytesForCurrentThread());
        Assert.Equal(new Vector3(501), r);
    }
}

/// <summary>The "reflection + CreateDelegate" strategy (no generated code). Same collection: it flips a global flag.</summary>
[Collection("bindings")]
public class DelegateInvokerTests
{
    static T WithoutGenerated<T>(Func<T> f)
    {
        SlimBindings.UseGeneratedWrappers = false;
        try { return f(); } finally { SlimBindings.UseGeneratedWrappers = true; }
    }

    [Fact]
    public void UsesDelegates()
    {
        var d = WithoutGenerated(() => new SlimScript().Parse("using System.Numerics; var a = new Vector3(1, 2, 3); var b = a + a * 2; b.Length()").Disassemble());
        Assert.Contains("CallD", d);
        Assert.DoesNotContain("CallW", d);
    }

    [Fact]
    public void Results()
    {
        Assert.Equal(new Vector3(3, 6, 9), WithoutGenerated(() => new SlimScript().Parse("using System.Numerics; var a = new Vector3(1, 2, 3); a + a * 2")).Run());
        Assert.Equal(2, WithoutGenerated(() => new SlimScript().Parse("using SlimCs.Tests; var m = new Mutable(); m.Bump(); m.Bump(); m.X")).Run());
        Assert.Equal(true, WithoutGenerated(() => new SlimScript().Parse("using SlimCs.Tests; var m = new Mutable(); m.Flag = true; m.Flag")).Run());
        Assert.Equal(1.5, WithoutGenerated(() => new SlimScript().Parse("Math.Max(1.5, -2.0)")).Run());
        var f = WithoutGenerated(() => SlimScript.Compile<Counter, int>("c", "c.Add(3); c.Count += 10; c.Name = \"n\" + c.Count; c.Count"));
        var counter = new Counter();
        Assert.Equal(13, f(counter));
        Assert.Equal("n13", counter.Name);
    }

    [Fact]
    public void NoAllocation()
    {
        var f = WithoutGenerated(() => SlimScript.Compile<Vector3, int, Vector3>("v", "n", "var a = v; for (int i = 0; i < n; i++) a = a + v * 0.5f; a"));
        f(Vector3.One, 10);
        long before = GC.GetAllocatedBytesForCurrentThread();
        var r = f(Vector3.One, 1000);
        Assert.Equal(before, GC.GetAllocatedBytesForCurrentThread());
        Assert.Equal(new Vector3(501), r);
    }
}
