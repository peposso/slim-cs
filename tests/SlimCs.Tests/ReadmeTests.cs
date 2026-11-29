using SlimCs;

namespace SlimCs.Tests;

/// <summary>The examples of README.md (they must keep working).</summary>
public class ReadmeTests
{
    public sealed class Player { public int Hp = 100; }

    [Fact]
    public void Examples()
    {
        Assert.Equal(3, SlimScript.Run("var a = 1; a + 2"));
        Assert.Equal(10f, SlimScript.Compile<float, float>("x", "x * x + 1")(3));
        var player = new Player();
        var engine = new SlimScript { MaxSteps = 1_000_000, MaxDepth = 200 };
        engine.SetGlobal("player", player);
        var p = engine.Parse("player.Hp -= 10; player.Hp");
        Assert.Equal(90, p.Evaluate<int>());
        Assert.Equal(80, p.Evaluate<int>());
        Assert.Equal(80, player.Hp);
    }
}
