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

/// <summary>Methods whose last parameter is ref / out, called through the delegate invokers (LF / LA shapes).</summary>
public class LastRefCallTests
{
    [Theory]
    [InlineData("using System.Collections.Generic; var d = new Dictionary<int, int>(); d[3] = 7; int a = d.TryGetValue(3, out int c) ? c : -1; d.TryGetValue(4, out int e); a * 10 + e", 70)]
    [InlineData("using System.Collections.Generic; var d = new Dictionary<string, string>(); d[\"k\"] = \"vv\"; d.TryGetValue(\"k\", out var s); s.Length", 2)]
    [InlineData("using System.Collections.Generic; var d = new Dictionary<int, bool>(); d[1] = true; bool b = false; int r = 0; if (d.TryGetValue(1, out b) && b) r = 1; r", 1)]
    [InlineData("using System.Collections.Generic; var d = new Dictionary<int, char>(); d[1] = 'x'; d.TryGetValue(1, out char ch); (int)ch", 120)]
    [InlineData("int.TryParse(\"123\", out int v) ? v : -1", 123)]
    [InlineData("double.TryParse(\"oops\", out double v) ? 1 : (int)v - 5", -5)]
    public void LastRef(string src, int expected) => Assert.Equal(expected, SlimScript.Run(src));
}

public class LongBranchTests
{
    [Theory]
    [InlineData("int c = 0; for (long j = 0; j < 10; j += 3) c++; c", 4)]
    [InlineData("long a = 5000000000, b = 5000000001; int r = 0; if (a < b) r |= 1; if (a <= a) r |= 2; if (b > a) r |= 4; if (a >= b) r |= 8; if (a == b) r |= 16; if (a != b) r |= 32; r", 39)]
    [InlineData("long a = -1; int n = 3; a < n ? 1 : 0", 1)]
    [InlineData("uint x = 0xFFFFFFF0u; (int)((x >> 4) % 1000u) + (x / 3u > 1000u ? 1 : 0)", 456)]
    public void Branches(string src, int expected) => Assert.Equal(expected, SlimScript.Run(src));
}
