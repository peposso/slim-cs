using SlimCs;

namespace SlimCs.Tests;

/// <summary>SlimScript.Parse with several sources (SourceFiles).</summary>
public class MultiSourceTests
{
    [Fact]
    public void ClassesAndFunctionsAcrossSources()
    {
        var p = new SlimScript().Parse(
            ("Enemy.cs", "namespace Game;\nclass Enemy { public int Hp; public Enemy(int hp) { Hp = hp; } public int Hit(int d) => Hp -= d; }"),
            ("Util.cs", "using System.Text;\nstatic int Twice(int x) => x * 2;"),
            ("Main.cs", "var e = new Enemy(10); e.Hit(Twice(2)); var sb = new StringBuilder(); sb.Append(e.Hp); sb.ToString()"));
        Assert.Equal("6", p.Evaluate<string>());
    }

    [Fact]
    public void StatementsRunInSourceOrder()
    {
        var p = new SlimScript().Parse(("a", "var s = 1;"), ("b", "s = s * 10 + 2;"), ("c", "s"));
        Assert.Equal(12, p.Evaluate<int>());
    }

    [Fact]
    public void CompileErrorNamesTheSource()
    {
        var e = Assert.Throws<SlimCsException>(() => new SlimScript().Parse(("a.cs", "var x = 1;\n"), ("b.cs", "var y = 2;\nvar z = nope;")));
        Assert.Equal("b.cs", e.File);
        Assert.Equal(2, e.Line);
        Assert.Equal(9, e.Column);
        Assert.StartsWith("b.cs(2,9): ", e.Message);
    }

    [Fact]
    public void RuntimeErrorNamesTheSource()
    {
        var p = new SlimScript().Parse(("a.cs", "string s = null;\n"), ("b.cs", "\n  s.Length"));
        var e = Assert.Throws<SlimCsException>(() => p.Evaluate<int>());
        Assert.Equal("b.cs", e.File);
        Assert.Equal(2, e.Line);
    }

    [Fact]
    public void OneSourceHasNoFile()
    {
        var e = Assert.Throws<SlimCsException>(() => new SlimScript().Parse("var z = nope;"));
        Assert.Null(e.File);
    }
}
