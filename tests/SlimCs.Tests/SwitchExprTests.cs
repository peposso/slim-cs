using SlimCs;

namespace SlimCs.Tests;

/// <summary>`x switch { ... }` (SwitchExpr: the subject once, the arms in order, a throwing arm when none takes everything).</summary>
public class SwitchExprTests
{
    const string Pre = "enum Color { Red, Green, Blue }\nabstract class Shape { } class Circle : Shape { public double R = 2; } class Sq : Shape { public double S = 3; }\n";

    [Theory]
    [InlineData("Color c = Color.Green; c switch { Color.Red => \"r\", Color.Green => \"g\", _ => \"b\" }", "g")]
    [InlineData("int n = 5; n switch { < 0 => \"neg\", 0 => \"zero\", >= 1 and <= 9 => \"small\", _ => \"big\" }", "small")]
    [InlineData("int n = 50; n switch { < 0 => \"neg\", 0 or 1 => \"bit\", _ => \"big\" }", "big")]
    [InlineData("Shape s = new Sq(); (s switch { Circle c => c.R, Sq q when q.S > 10 => -1.0, Sq q => q.S * q.S, _ => 0.0 }).ToString()", "9")]
    [InlineData("object o = \"abc\"; (o switch { string str => str.Length, null => -1, _ => 0 }).ToString()", "3")]
    [InlineData("object o = 7L; (o switch { int i => i * 2, long l when l > 5 => l * 3, long l => l, _ => 0L }).ToString()", "21")]
    [InlineData("object o = 1; (o switch { int i => i + 1, _ => 0 }).ToString()", "2")]
    [InlineData("object o = null; (o switch { string str => str.Length, null => -1, _ => 0 }).ToString()", "-1")]
    [InlineData("int x = 7; (x switch { var v when v > 5 => v * 10, var v => v } + 1).ToString()", "71")]
    [InlineData("int k = 2; (k switch { 1 => 1L, 2 => 2, _ => 3 }).ToString()", "2")]       // int arms widen to long
    [InlineData("int k = 3; k switch { 1 => \"a\", 2 => null, _ => \"c\" }", "c")]         // null arm of a reference type
    [InlineData("int a = 1, b = 2; (a switch { 1 => b switch { 2 => 12, _ => 10 }, _ => 0 }).ToString()", "12")] // nested
    [InlineData("var f = (int n) => n switch { 0 => \"z\", _ => \"nz\" }; f(0) + f(3)", "znz")] // in a lambda
    [InlineData("int calls = 0; int Next() { calls++; return 2; } var r = Next() switch { 1 => \"a\", 2 => \"b\", _ => \"c\" }; r + calls", "b1")] // the subject once
    public void Values(string src, string expected) => Assert.Equal(expected, SlimScript.Run(Pre + src));

    [Fact]
    public void NoArmThrows()
    {
        var f = SlimScript.Compile<int, string>("n", "n switch { 1 => \"one\", 2 => \"two\" }");
        Assert.Equal("two", f(2));
        Assert.Throws<System.InvalidOperationException>(() => f(3));
    }

    [Theory]
    [InlineData("int n = 1; n switch { 1 => \"a\", _ => 2 }")]            // the arms' types do not agree
    [InlineData("int n = 1; n switch { 1 when n => 1, _ => 0 }")]          // the guard is not a bool
    public void Errors(string src) => Assert.Throws<SlimCsException>(() => SlimScript.Run(src));
}
