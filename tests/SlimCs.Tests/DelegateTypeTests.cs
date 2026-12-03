namespace SlimCs.Tests;

/// <summary>A delegate type with default values is a type of its own (ScriptGenericType.Alias), not its Func / Action.</summary>
public class DelegateTypeTests
{
    [Theory]
    [InlineData("delegate int A(int x, int y = 1); delegate int B(int x, int y = 2); A a = (x, y) => x + y; B b = (x, y) => x + y; return a(10) * 100 + b(10);", 1112)]
    [InlineData("delegate int A(int x, int y = 1); delegate int B(int x, int y = 2); B b = (x, y) => x * y; A a = (x, y) => x * y; return b(10) * 100 + a(10);", 2010)]
    [InlineData("delegate int A(int x, int y = 3); A a = (x, y) => x - y; Func<int, int, int> f = a; A g = (x, y) => f(x, y) + 1; return g(10);", 8)]
    [InlineData("delegate int A(int x, int y = 3); int Use(A a) => a(1); return Use((x, y) => x + y);", 4)]
    [InlineData("delegate int A(int x, int y = 3); var l = new List<A> { (x, y) => x * y }; return l[0](5);", 15)]
    [InlineData("class P { public delegate int A(int x, int y = 4); public A F = (x, y) => x + y; } return new P().F(1);", 5)]
    public void DefaultsFollowTheType(string code, int expected) => Assert.Equal(expected, SlimScript.Run("using System; using System.Collections.Generic; " + code));
}
