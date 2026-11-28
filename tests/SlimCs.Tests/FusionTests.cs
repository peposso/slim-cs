using System;
using SlimCs;

namespace SlimCs.Tests;

/// <summary>Fused instructions from the opcode profile (docs/PERF_NOTES.md): same results as the plain sequence.</summary>
public class FusionTests
{
    [Theory]
    // null-test branches
    [InlineData("string s = null; int r = 0; if (s == null) r += 1; if (null != s) r += 10; if (s != null) r += 100; r", 1)]
    [InlineData("string s = \"x\"; s == null ? 1 : s != null ? 2 : 3", 2)]
    [InlineData("int c = 0; string s = null; while (s == null) { c++; if (c == 3) s = \"\"; } c", 3)]
    // a[i] = b[j]
    [InlineData("var a = new int[] { 1, 2, 3 }; var b = new int[3]; for (int i = 0; i < 3; i++) b[2 - i] = a[i]; b[0] * 100 + b[1] * 10 + b[2]", 321)]
    [InlineData("var a = new long[] { 5, 6 }; a[0] = a[1]; (int)(a[0] + a[1])", 12)]
    [InlineData("var a = new int[2]; try { a[0] = a[2]; return 0; } catch (IndexOutOfRangeException) { return 7; }", 7)]
    [InlineData("int[] a = null; var b = new int[1]; try { b[0] = a[0]; return 0; } catch (NullReferenceException) { return 8; } catch (Exception) { return 9; }", -1)]
    // argument pairs + call results (Mov12x2, MovJmp*)
    [InlineData("int Add(int x, int y) => x + y; long L(long x, long y) => x * y; Add(2, 3) + (int)L(4, 5)", 25)]
    public void Fused(string src, int expected)
    {
        if (expected == -1) { var r = SlimScript.Run(src); Assert.True(r is 8 or 9); return; }
        Assert.Equal(expected, SlimScript.Run(src));
    }

    [Fact]
    public void MulAddRoundsLikeCSharp()
    {
        float a = 1.1f, b = 3.3f, c = -3.63f;
        float expected = a * b + c, e2 = a * b - c, e3 = c - a * b;
        var f = SlimScript.Compile<float, float, float, float>("a", "b", "c", "a * b + c");
        var g = SlimScript.Compile<float, float, float, float>("a", "b", "c", "a * b - c");
        var h = SlimScript.Compile<float, float, float, float>("a", "b", "c", "c - a * b");
        Assert.Equal(expected, f(a, b, c));
        Assert.Equal(e2, g(a, b, c));
        Assert.Equal(e3, h(a, b, c));
        var d = SlimScript.Compile<double, double, double, double>("a", "b", "c", "c + a * b");
        Assert.Equal(-3.63 + 1.1 * 3.3, d(1.1, 3.3, -3.63));
    }
}

public class ElemCompoundTests
{
    [Theory]
    [InlineData("var a = new double[] { 1, 2 }; double x = 3, y = 4; a[1] -= x * y; a[0] += x; (int)(a[0] * 100 + a[1])", 390)]
    [InlineData("var a = new float[] { 1 }; var b = new float[] { 2 }; a[0] += b[0] * 0.5f; (int)(a[0] * 10)", 20)]
    [InlineData("var a = new int[] { 5 }; int k = 2; a[0] -= k + 1; a[0] += 10; a[0]", 12)]
    // the old element value is read before a call on the right side runs (no fusion here)
    [InlineData("var a = new int[] { 1 }; int F() { a[0] = 100; return 1; } a[0] += F(); a[0]", 2)]
    [InlineData("var a = new int[1]; try { a[3] += 1; return 0; } catch (IndexOutOfRangeException) { return 5; }", 5)]
    public void Compound(string src, int expected) => Assert.Equal(expected, SlimScript.Run(src));
}

public class UsingPriorityTests
{
    [Fact]
    public void UsingWinsOverRegisteredSimpleName()
    {
        SlimBindings.RegisterType(typeof(SlimCs.Tests.Other.Stopwatch));
        Assert.Equal(42, SlimScript.Run("Stopwatch.Tag"));
        Assert.Equal(true, SlimScript.Run("using System.Diagnostics; Stopwatch.Frequency > 0"));
    }
}
