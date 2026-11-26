using System.Collections.Generic;
using System.Numerics;
using SlimCs;

namespace SlimCs.Tests;

public class ArrayTests
{
    [Theory]
    [InlineData("var a = new int[3]; a[0] = 1; a[1] = 2; a[2] = a[0] + a[1]; a[2]", 3)]
    [InlineData("int[] a = new int[] { 1, 2, 3, 4 }; int s = 0; for (int i = 0; i < a.Length; i++) s += a[i]; s", 10)]
    [InlineData("var a = new int[2] { 5, 6 }; a[1] += 10; a[1]", 16)]
    [InlineData("var a = new int[2]; a[1]++; ++a[1]; int x = a[1]++; x * 10 + a[1]", 23)]
    [InlineData("var a = new int[] { 3, 4, 5 }; int s = 0; foreach (var x in a) s += x; s", 12)]
    [InlineData("var a = new int[] { 3, 4, 5 }; int s = 0; foreach (int x in a) { if (x == 4) continue; s += x; } s", 8)]
    [InlineData("var a = new int[] { 3, 4, 5 }; int s = 0; foreach (var x in a) { if (x == 4) break; s += x; } s", 3)]
    [InlineData("var a = new int[0]; int s = 7; foreach (var x in a) s = 0; s", 7)]
    [InlineData("var s = \"abc\"; int n = 0; foreach (var c in s) n += c - 'a'; n + s.Length * 10 + s[2]", 3 + 30 + 'c')]
    [InlineData("var b = new bool[3]; b[1] = true; (b[0] ? 1 : 0) + (b[1] ? 2 : 0)", 2)]
    [InlineData("var c = new char[] { 'x', 'y' }; c[0] = 'z'; c[0] + c[1]", 'z' + 'y')]
    [InlineData("var a = new int[] { 1, 2 }; var b = a; b[0] = 9; a[0]", 9)]
    [InlineData("var a = new int[4]; int i = 0; a[i++] = 5; a[i++] += 6; a[0] * 100 + a[1] * 10 + i", 562)]
    public void Int(string src, int expected) => Assert.Equal(expected, SlimScript.Run(src));

    [Fact]
    public void LongDoubleFloat()
    {
        Assert.Equal(5000000000L, SlimScript.Run("var a = new long[2]; a[1] = 5000000000; a[1]"));
        Assert.Equal(3.5, SlimScript.Run("var a = new double[] { 1.5, 2 }; a[0] + a[1]"));
        Assert.Equal(2.5f, SlimScript.Run("var a = new float[] { 1, 1.5f }; a[0] + a[1]"));
    }

    [Fact]
    public void StringsAndStructs()
    {
        Assert.Equal("ab", SlimScript.Run("var a = new string[] { \"a\", null }; a[1] = \"b\"; a[0] + a[1]"));
        Assert.Equal(new Vector3(1, 7, 3), SlimScript.Run("using System.Numerics; var a = new Vector3[2]; a[1] = new Vector3(1, 2, 3); var v = a[1]; v.Y = 7; a[0] = v; a[0]"));
        Assert.Equal(6f, SlimScript.Run("using System.Numerics; var a = new Vector3[] { new Vector3(1, 2, 3) }; float s = 0; foreach (var v in a) s += v.X + v.Y + v.Z; s"));
    }

    [Fact]
    public void ParametersAndResult()
    {
        var sum = SlimScript.Compile<int[], int>("a", "int s = 0; foreach (var x in a) s += x; s");
        Assert.Equal(6, sum(new[] { 1, 2, 3 }));
        var make = SlimScript.Compile<int, int[]>("n", "var a = new int[n]; for (int i = 0; i < n; i++) a[i] = i * i; a");
        Assert.Equal(new[] { 0, 1, 4 }, make(3));
    }

    [Fact]
    public void ListIndexerAndForeach()
    {
        var f = SlimScript.Compile<List<int>, int>("l", "l[0] = 10; l[1] += 5; int s = 0; foreach (var x in l) s += x; s + l.Count");
        var l = new List<int> { 1, 2, 3 };
        Assert.Equal(10 + 7 + 3 + 3, f(l));
        Assert.Equal(7, l[1]);
    }

    [Fact]
    public void Errors()
    {
        Assert.Throws<System.IndexOutOfRangeException>(() => SlimScript.Run("var a = new int[2]; a[2]"));
        Assert.Throws<System.IndexOutOfRangeException>(() => SlimScript.Run("var a = new int[2]; a[-1] = 1; 0"));
        Assert.Throws<System.NullReferenceException>(() => SlimScript.Run("int[] a = null; a[0]"));
        Assert.Throws<System.NullReferenceException>(() => SlimScript.Run("int[] a = null; a.Length"));
        Assert.Throws<SlimCsException>(() => SlimScript.Run("var a = new int[2]; a[1.5]"));
        Assert.Throws<SlimCsException>(() => SlimScript.Run("var a = new int[2] { 1 }; 0"));
        Assert.Throws<SlimCsException>(() => SlimScript.Run("var a = 1; foreach (var x in a) a = x; 0"));
    }

    [Fact]
    public void NoAllocationInElementLoop()
    {
        var f = SlimScript.Compile<int[], int>("a", "int s = 0; foreach (var x in a) s += x; for (int i = 0; i < a.Length; i++) a[i] = a[i] + 1; s");
        var arr = new int[100];
        f(arr);
        long before = System.GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 100; i++) f(arr);
        Assert.Equal(before, System.GC.GetAllocatedBytesForCurrentThread());
    }
}
