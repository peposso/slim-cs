using System;
using System.Collections.Generic;
using SlimCs;
using Xunit;
using Xunit.Abstractions;

namespace SlimCs.Tests;

/// <summary>Bytes allocated per call after warm-up (docs/GC.md). Upper bounds: a regression shows as a failure.</summary>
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
    public void CapturingLambdaFrame()
    {
        // FreshFrames: a new frame per call; its call-record array is no longer part of it (P0-1)
        var f = SlimScript.Compile<int, int>("n", "int k = n; Func<int, int> g = x => x + k; int s = 0; for (int i = 0; i < 100; i++) s += g(i); s");
        Assert.True(PerCall("capturing lambda", () => f(3)) <= 400);
    }
}
