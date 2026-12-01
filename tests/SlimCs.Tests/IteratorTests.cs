using SlimCs;
using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using Xunit;

namespace SlimCs.Tests;

/// <summary>yield (CompilerIterators / ScriptIter): the same values as C#.</summary>
public class IteratorTests
{
    [Theory]
    [InlineData("IEnumerable<int> Range(int n) { for (int i = 0; i < n; i++) yield return i * i; } int s = 0; foreach (var x in Range(4)) s += x; s", 14)]
    // two iterators of one function, interleaved: each keeps its own locals
    [InlineData("IEnumerator<int> Count(int a) { for (int i = 0; i < 3; i++) yield return a + i; } var p = Count(10); var q = Count(20); p.MoveNext(); q.MoveNext(); p.MoveNext(); p.Current * 100 + q.Current", 1120)]
    [InlineData("IEnumerable<int> F() { yield return 1; yield break; } int s = 0; foreach (var x in F()) s += x; s", 1)]
    [InlineData("IEnumerable<int> F(int n) { if (n > 2) yield break; yield return n; } F(1).Count() * 10 + F(5).Count()", 10)]
    // recursive: a tree walk (the function runs while another iterator of it is stopped)
    // the non-generic IEnumerator (Unity's coroutines)
    [InlineData("IEnumerator Co() { yield return null; yield return 5; yield return \"x\"; } var e = Co(); int n = 0; while (e.MoveNext()) n++; n", 3)]
    [InlineData("IEnumerable<int> Evens(int n) { for (int i = 0; i < n; i++) if (i % 2 == 0) yield return i; } Evens(10).Sum()", 20)]
    // IEnumerable: enumerated again from the start
    [InlineData("IEnumerable<int> Evens(int n) { for (int i = 0; i < n; i++) if (i % 2 == 0) yield return i; } var e = Evens(5); e.Sum() * 100 + e.Count()", 603)]
    [InlineData("IEnumerable<long> Big() { long v = 1; while (true) { yield return v; v *= 3; } } Big().Skip(3).First() == 27 ? 1 : 0", 1)]
    // closures made in an iterator body keep their own variables
    [InlineData("IEnumerable<Func<int>> Fs() { for (int i = 0; i < 3; i++) { int j = i * 10; yield return () => j; } } var l = Fs().ToList(); l[0]() + l[1]() * 2 + l[2]() * 3", 80)]
    // an iterator of a class's method sees the object
    [InlineData("class Bag { public int[] Items = new[] { 3, 4 }; public IEnumerable<int> Twice() { foreach (var x in Items) { yield return x; yield return x; } } } new Bag().Twice().Sum()", 14)]
    // a try / catch in an iterator body (not around a yield): its handler found when the body goes on mid-way
    [InlineData("IEnumerable<int> F() { yield return 1; int r; try { throw new Exception(); } catch (Exception) { r = 2; } yield return r; } F().Sum()", 3)]
    public void Values(string src, int expected)
    {
        var full = "using System.Linq; using System.Collections;\n" + src;
        Assert.Equal(expected, SlimScript.Run(full));
        Assert.Equal(expected, SlimScript.Compile<int, int>("n0", full)(0));
    }

    [Fact]
    public void Recursive()
    {
        // a tree walk: the function runs while another iterator of it is stopped
        Assert.Equal("3,21,111,111", SlimScript.Run("IEnumerable<int> Walk(int d) { yield return d; if (d > 0) foreach (var x in Walk(d - 1)) yield return x * 10 + 1; } string.Join(\",\", Walk(3))"));
    }

    [Fact]
    public void Strings()
    {
        Assert.Equal("a1,ab2", SlimScript.Run("IEnumerable<string> W() { string acc = \"\"; double d = 0.5; foreach (var c in new[] { \"a\", \"b\" }) { acc += c; d *= 2; yield return acc + d; } } string.Join(\",\", W())"));
    }

    [Fact]
    public void FromTheHost()
    {
        var p = new SlimScript().Parse("using System.Collections; IEnumerable<int> Range(int n) { for (int i = 0; i < n; i++) yield return i * i; } IEnumerator Co(int k) { for (int i = 0; i < k; i++) yield return i; }");
        p.Run();
        var range = p.Evaluate<Func<int, IEnumerable<int>>>("Range")!;
        Assert.Equal(new[] { 0, 1, 4, 9 }, range(4).ToArray());
        Assert.Equal(new[] { 0, 1 }, range(2).ToArray());
        var co = p.Evaluate<Func<int, IEnumerator>>("Co")!(3);
        var got = new List<object?>();
        while (co.MoveNext()) got.Add(co.Current);
        Assert.Equal(new object?[] { 0, 1, 2 }, got);
        Assert.False(co.MoveNext());
    }

    [Fact]
    public void ExceptionEndsIt()
    {
        Assert.Equal(12, SlimScript.Run("IEnumerable<int> F() { yield return 1; throw new InvalidOperationException(); } var e = F().GetEnumerator(); e.MoveNext(); int r = e.Current * 10; try { e.MoveNext(); } catch (InvalidOperationException) { r += 2; } r"));
    }

    [Theory]
    [InlineData("IEnumerable<int> F() { yield return 1; return; } 0")]
    [InlineData("int F() { yield return 1; } 0")]
    [InlineData("IEnumerable<int> F() { try { yield return 1; } finally { } } 0")]
    public void Errors(string src) => Assert.Throws<SlimCsException>(() => SlimScript.Run(src));
}
