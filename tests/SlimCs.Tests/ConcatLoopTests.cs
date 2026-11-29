using System;
using SlimCs;
using Xunit;
using Xunit.Abstractions;

namespace SlimCs.Tests;

/// <summary>`s += e` in a loop through a StringBuilder (docs/PERF_NOTES.md (GC P1-4)): the same strings as the plain concatenation.</summary>
public class ConcatLoopTests
{
    readonly ITestOutputHelper _out;
    public ConcatLoopTests(ITestOutputHelper o) => _out = o;

    [Theory]
    [InlineData("string s = \"a\"; for (int i = 0; i < 5; i++) s += i; s", "a01234")]
    [InlineData("string s = null; for (int i = 0; i < 3; i++) s += \"x\"; s", "xxx")]
    [InlineData("string s = \"\"; int i = 0; while (i < 4) { if (i % 2 == 0) s += \"e\"; else s += i; i++; } s", "e1e3")]
    [InlineData("string s = \"\"; foreach (var c in \"abc\") s += c; s", "abc")]
    [InlineData("string s = \"\"; for (int i = 0; i < 10; i++) { if (i == 3) break; if (i == 1) continue; s += i; } s", "02")]
    [InlineData("string s = \"\"; for (int i = 0; i < 3; i++) s += 1.5; s", "1.51.51.5")]
    [InlineData("string s = \"\"; for (int i = 0; i < 3; i++) s += (string)null; s + \"|\"", "|")]
    [InlineData("string s = \"\"; for (int i = 0; i < 2; i++) for (int j = 0; j < 2; j++) s += i * 10 + j; s", "011011")]
    // not rewritten (s is read in the loop / by a lambda / in a try / the loop returns): still right
    [InlineData("string s = \"\"; for (int i = 0; i < 3; i++) { s += i; s += s.Length; } s", "011325")]
    [InlineData("string s = \"\"; Func<int> len = () => s.Length; int t = 0; for (int i = 0; i < 3; i++) { s += \"ab\"; t += len(); } s + t", "ababab12")]
    [InlineData("string s = \"\"; try { for (int i = 0; i < 3; i++) { s += i; if (i == 1) throw new Exception(); } } catch (Exception) { } s", "01")]
    [InlineData("string F() { string s = \"\"; for (int i = 0; i < 5; i++) { s += i; if (i == 2) return s; } return s; } F()", "012")]
    [InlineData("string s = \"\"; for (int i = 0; i < 3; i++) s += i; for (int i = 0; i < 2; i++) s += \"-\"; s", "012--")]
    public void SameStrings(string src, string expected) => Assert.Equal(expected, SlimScript.Run("using System; " + src));

    [Fact]
    public void LinearAllocation()
    {
        var f = SlimScript.Compile<int, int>("n", "string s = \"\"; for (int i = 0; i < n; i++) s += \"x\"; s.Length");
        Assert.Equal(100, f(100));
        f(100);
        long before = GC.GetAllocatedBytesForCurrentThread();
        f(100);
        long b = GC.GetAllocatedBytesForCurrentThread() - before;
        _out.WriteLine($"s += \"x\" x100: {b} B");
        Assert.True(b < 2000, $"{b} B"); // was 12.5 KB (O(n^2))
    }
}
