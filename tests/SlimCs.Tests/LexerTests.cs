using SlimCs;

namespace SlimCs.Tests;

/// <summary>Literals the Lexer reads from spans (numbers without a string copy, \u escapes, interpolation holes lexed with the string).</summary>
public class LexerTests
{
    [Theory]
    [InlineData("0xFF_FF", 65535L)]
    [InlineData("0x00000000000000000FF", 255L)]
    [InlineData("0b1010_1010", 170L)]
    [InlineData("0b0000000000000000000000000000000000000000000000000000000000000000001", 1L)]
    [InlineData("0x7FFF_FFFF_FFFF_FFFFL", long.MaxValue)]
    [InlineData("1_000", 1000L)]
    public void Integers(string lit, long expected) => Assert.Equal(expected, System.Convert.ToInt64(SlimScript.Run(lit)));

    [Theory]
    [InlineData("1_000.5", 1000.5)]
    [InlineData("1e3", 1000.0)]
    [InlineData("2_5e-1", 2.5)]
    [InlineData("1_5f", 15.0)]
    [InlineData(".5", 0.5)]
    public void Reals(string lit, double expected) => Assert.Equal(expected, System.Convert.ToDouble(SlimScript.Run(lit)));

    [Theory]
    [InlineData("0x1_0000_0000_0000_0000")]
    [InlineData("0b1_0000000000000000000000000000000000000000000000000000000000000000")]
    [InlineData("0x_FF")]
    [InlineData("1_")]
    [InlineData("1_.5")]
    [InlineData("\"\\u00zz\"")]
    public void BadLiterals(string lit) => Assert.Throws<SlimCsException>(() => SlimScript.Run(lit));

    [Fact]
    public void UnicodeEscape() => Assert.Equal("Aé", SlimScript.Run("\"\\u0041\\u00e9\""));

    [Fact]
    public void NestedInterpolation() => Assert.Equal("[2] x=3", SlimScript.Run("int x = 3; $\"[{$\"{1 + 1}\"}] x={x}\""));

    [Fact]
    public void ErrorInNestedHole()
    {
        var e = Assert.Throws<SlimCsException>(() => new SlimScript().Parse("var s = $\"{$\"{nope}\"}\";"));
        Assert.Equal(1, e.Line);
        Assert.Equal(15, e.Column);
    }
}
