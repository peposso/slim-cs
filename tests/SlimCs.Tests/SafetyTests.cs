using System;
using System.Linq;
using System.Threading;

namespace SlimCs.Tests;

/// <summary>The limits of docs/SAFETY.md: a script that is too deep, loops forever or writes a readonly field fails with a SlimCsException.</summary>
public class SafetyTests
{
    static string R(string s, int n) => string.Concat(Enumerable.Repeat(s, n));

    /// <summary>Runs f on a thread with a small stack (a stack overflow would end the test host: it must not happen).</summary>
    static T OnStack<T>(int kb, Func<T> f)
    {
        T r = default!; Exception? ex = null;
        var t = new Thread(() => { try { r = f(); } catch (Exception e) { ex = e; } }, kb * 1024);
        t.Start(); t.Join();
        if (ex != null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(ex).Throw();
        return r;
    }

    [Theory]
    [InlineData("1", "+1")]
    [InlineData("var s = \"x\"; s", ".ToString()")]
    [InlineData("var a = new int[1]; a", "[0]")]
    public void DeepExpression_IsAnError(string head, string link)
    {
        Assert.Equal(51, new SlimScript().Parse("1" + R("+1", 50)).Run());
        var e = Assert.Throws<SlimCsException>(() => new SlimScript().Parse(head + R(link, 200)).Run());
        Assert.Contains("MaxExpressionDepth", e.Message);
        Assert.Throws<SlimCsException>(() => SlimScript.Run(head + R(link, 200)));
        Assert.Throws<SlimCsException>(() => new SlimScript { MaxExpressionDepth = 20 }.Parse("1" + R("+1", 30)));
    }

    [Theory]
    [InlineData("1", "+1")]
    [InlineData("var s = \"x\"; s", ".ToString()")]
    [InlineData("var b = true; ", "b ? 1 : ", "0")]
    public void DeepExpression_PastTheLimit_StopsBeforeTheStackEnds(string head, string link, string tail = "")
    {
        // the depth limit lifted: the stack check stops the compiler (and the parser) instead of an overflow
        var src = head + R(link, 20_000) + tail;
        var e = OnStack(1024, () => Assert.Throws<SlimCsException>(() => new SlimScript { MaxExpressionDepth = int.MaxValue }.Parse(src)));
        Assert.Contains("深すぎ", e.Message);
    }

    [Fact]
    public void MaxNesting_StopsTheParser()
    {
        var e = Assert.Throws<SlimCsException>(() => new SlimScript().Parse(R("(", 200) + "1" + R(")", 200)));
        Assert.Contains("64", e.Message);
    }

    [Fact]
    public void MaxSteps_StopsAnEndlessLoop()
    {
        Assert.Throws<SlimCsException>(() => new SlimScript { MaxSteps = 1000 }.Parse("while (true) { } 0").Run());
        Assert.Equal(10, new SlimScript { MaxSteps = 1000 }.Parse("int n = 0; for (int i = 0; i < 10; i++) n++; n").Run());
        // the static Run has a limit of its own
        Assert.Throws<SlimCsException>(() => SlimScript.Run("long n = 0; while (true) n++; n"));
    }

    [Fact]
    public void MaxDepth_StopsRecursion()
    {
        var e = Assert.Throws<SlimCsException>(() => new SlimScript { MaxDepth = 20 }.Parse("int F(int n) => n == 0 ? 0 : 1 + F(n - 1); F(100)").Run());
        Assert.Contains("20", e.Message);
        Assert.Equal(10, new SlimScript { MaxDepth = 20 }.Parse("int F(int n) => n == 0 ? 0 : 1 + F(n - 1); F(10)").Run());
    }

    [Theory]
    [InlineData("var d = new DateTime(2020, 1, 1); d._dateData = 0; d.Year")]
    [InlineData("var d = new DateTime(2020, 1, 1); d._dateData += 1; d.Year")]
    [InlineData("String.Empty = \"x\"; 0")]
    [InlineData("var k = new System.Collections.Generic.KeyValuePair<int, int>(1, 2); k.key = 3; k.Key")]
    public void ReadonlyHostField_CannotBeAssigned(string src)
    {
        var e = Assert.Throws<SlimCsException>(() => new SlimScript().Parse(src));
        Assert.Contains("readonly", e.Message);
    }

    [Fact]
    public void WritableFields_StillAssign()
    {
        Assert.Equal(5, SlimScript.Run("var t = (1, 2); t.Item1 = 5; t.Item1"));
        Assert.Equal(3, SlimScript.Run("class C { public int X; } var c = new C(); c.X = 3; c.X"));
    }

#if DEBUG
    [Fact]
    public void ConcurrentRuns_AreReported()
    {
        var gate = new ManualResetEventSlim();
        var inside = new ManualResetEventSlim();
        var f = SlimScript.Compile<Func<int>, int>("wait", "wait()");
        var t = new Thread(() => f(() => { inside.Set(); gate.Wait(); return 1; }));
        t.Start();
        inside.Wait();
        try { Assert.Throws<InvalidOperationException>(() => f(() => 2)); }
        finally { gate.Set(); t.Join(); }
        Assert.Equal(2, f(() => 2)); // (the same thread again: re-entrant runs still work)
    }
#endif

    /// <summary>Random token soup: the compiler fails with SlimCsException (or compiles), and never with anything else.</summary>
    [Fact]
    public void Fuzz_OnlySlimCsExceptions()
    {
        string[] toks = { "1", "x", "var", "=", "+", "(", ")", "{", "}", ";", "if", "while", "class", "C", ".", "[", "]", ",", "=>", "?", ":", "new", "int", "\"s\"", "return", "<", ">", "!", "for", "foreach", "in", "switch", "case", "default", "try", "catch", "throw", "null", "is", "as", "ref", "out" };
        var rnd = new Random(1234);
        var bad = new System.Collections.Generic.List<string>();
        for (int i = 0; i < 30000 && bad.Count < 5; i++)
        {
            var src = string.Join(" ", Enumerable.Range(0, rnd.Next(1, 30)).Select(_ => toks[rnd.Next(toks.Length)]));
            try { new SlimScript().Parse(src); }
            catch (SlimCsException) { }
            catch (Exception e) { bad.Add($"{src}\n  -> {e.GetType().Name}: {e.Message}"); }
        }
        Assert.True(bad.Count == 0, string.Join("\n", bad));
    }
}
