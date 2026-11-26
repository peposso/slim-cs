using System;
using System.Collections.Generic;
using SlimCs;

namespace SlimCs.Tests;

public class Holder
{
    readonly Dictionary<Type, object> _parts = new Dictionary<Type, object> { [typeof(string)] = "part", [typeof(Counter)] = new Counter { Count = 5 } };
    public T Get<T>() where T : class => (T)_parts[typeof(T)];
    public static T Pick<T>(bool first, T a, T b) => first ? a : b;
    public static int Twice<T>(T x, Func<T, int> f) => f(x) * 2;
    public static T Make<T>() where T : new() => new T();
}

public class GenericMethodTests
{
    const string U = "using System.Collections.Generic; using System.Linq; using SlimCs.Tests; ";

    [Theory]
    [InlineData("var a = new int[] { 4, 5, 6 }; Array.IndexOf(a, 6)", 2)]                    // inferred from T[] and T
    [InlineData("var a = new int[] { 4, 5, 6 }; Array.IndexOf<int>(a, 5)", 1)]               // explicit
    [InlineData("Array.Empty<int>().Length", 0)]
    [InlineData("Holder.Pick(false, 1, 2)", 2)]
    [InlineData("Holder.Pick<long>(true, 1, 2) == 1 ? 1 : 0", 1)]
    [InlineData("var h = new Holder(); h.Get<Counter>().Count", 5)]
    [InlineData("var h = new Holder(); h.Get<string>().Length", 4)]
    [InlineData("Holder.Twice(21, x => x)", 42)]                                               // T from the non-lambda arg, then the lambda
    [InlineData("Holder.Twice(\"abc\", s => s.Length)", 6)]
    [InlineData("var l = new List<int>(); l.Add(1); l.Add(2); l.Add(3); Enumerable.Sum(l)", 6)] // List<int> -> IEnumerable<T>
    [InlineData("var l = new List<int>(); l.Add(1); l.Add(5); Enumerable.Count(Enumerable.Where(l, x => x > 2))", 1)]
    [InlineData("var l = Holder.Make<List<int>>(); l.Add(7); l[0]", 7)]
    [InlineData("var d = new Dictionary<string, int>(); d[\"a\"] = 3; Enumerable.First(d.Keys).Length + d[\"a\"]", 4)]
    public void Calls(string src, int expected) => Assert.Equal(expected, SlimScript.Run(U + src));

    [Fact]
    public void ComparisonOnMemberStillParses()
    {
        Assert.Equal(true, SlimScript.Run(U + "var c = new Counter(); c.Count < 2"));
        Assert.Equal(1, SlimScript.Run(U + "var c = new Counter(); int n = 3; c.Count < n && n > c.Count ? 1 : 0"));
    }

    [Fact]
    public void Errors()
    {
        Assert.Throws<SlimCsException>(() => SlimScript.Run(U + "Holder.Make<string>(); 0"));     // constraint: new()
        Assert.Throws<SlimCsException>(() => SlimScript.Run(U + "var h = new Holder(); h.Get<int>(); 0")); // constraint: class
        Assert.Throws<SlimCsException>(() => SlimScript.Run(U + "Holder.Pick(true, 1, \"x\"); 0"));  // conflicting T
    }
}
