using SlimCs;

namespace SlimCs.Tests;

/// <summary>Several sources in one script (SlimScript.Begin / ScriptBuilder, Parse((name, code), ...)).</summary>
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

    [Fact]
    public void BuilderReusesOneBuffer()
    {
        var buf = new char[256];
        var b = new SlimScript().Begin();
        foreach (var (name, code) in new[] { ("A.cs", "class A { public static int V = 40; }"), ("B.cs", "static int Two() => 2;"), ("Main.cs", "A.V + Two()") })
        {
            code.CopyTo(0, buf, 0, code.Length);
            b.Add(name, buf.AsSpan(0, code.Length));
            System.Array.Fill(buf, 'x'); // the builder must not read the buffer again
        }
        Assert.Equal(42, b.Build().Evaluate<int>());
    }

    [Fact]
    public void LexErrorNamesTheSource()
    {
        var b = new SlimScript().Begin().Add("a.cs", "var x = 1;".AsSpan());
        var e = Assert.Throws<SlimCsException>(() => b.Add("b.cs", "var y = 2;\n var s = \"open;".AsSpan()));
        Assert.Equal("b.cs", e.File);
        Assert.Equal(2, e.Line);
        Assert.Equal(10, e.Column);
    }

    [Fact]
    public void InterpolationHoleErrorNamesTheSource()
    {
        var e = Assert.Throws<SlimCsException>(() => new SlimScript().Parse(("a.cs", "var x = 1;"), ("b.cs", "var s = $\"{x} {nope}\";")));
        Assert.Equal("b.cs", e.File);
        Assert.Equal(1, e.Line);
        Assert.Equal(16, e.Column);
    }

    [Fact]
    public void BuildOnce()
    {
        var b = new SlimScript().Begin().Add("a", "1".AsSpan());
        b.Build();
        Assert.Throws<System.InvalidOperationException>(() => b.Build());
        Assert.Throws<System.InvalidOperationException>(() => b.Add("b", "2".AsSpan()));
    }

    [Fact]
    public void AddFromReader()
    {
        var big = "int s = 0;" + string.Concat(System.Linq.Enumerable.Repeat(" s += 1;", 2000)); // larger than the first buffer
        var b = new SlimScript().Begin()
            .Add("big.cs", new System.IO.StringReader(big))
            .Add("main.cs", new System.IO.StringReader("s"));
        Assert.Equal(2000, b.Build().Evaluate<int>());
    }

    static string TempDir()
    {
        var d = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "slimcs-multisource-" + System.Guid.NewGuid().ToString("N"));
        System.IO.Directory.CreateDirectory(d);
        return d;
    }

    [Fact]
    public void AddFileReadsUtf8AndUtf16()
    {
        var d = TempDir();
        try
        {
            var a = System.IO.Path.Combine(d, "a.cs"); var b = System.IO.Path.Combine(d, "b.cs");
            System.IO.File.WriteAllText(a, "static string Hi() => \"héllo\";", new System.Text.UTF8Encoding(true)); // with a BOM
            System.IO.File.WriteAllText(b, "Hi() + \"ー\"", System.Text.Encoding.Unicode);                      // UTF-16 LE, BOM
            Assert.Equal("héllo" + "ー", new SlimScript().Begin().AddFile(a).AddFile(b).Build().Evaluate<string>());
        }
        finally { System.IO.Directory.Delete(d, true); }
    }

    [Fact]
    public void AddDirectoryInPathOrderWithRelativeNames()
    {
        var d = TempDir();
        try
        {
            System.IO.Directory.CreateDirectory(System.IO.Path.Combine(d, "sub"));
            System.IO.File.WriteAllText(System.IO.Path.Combine(d, "b.cs"), "s = s * 10 + 2;");
            System.IO.File.WriteAllText(System.IO.Path.Combine(d, "a.cs"), "int s = 1;");
            System.IO.File.WriteAllText(System.IO.Path.Combine(d, "sub", "c.cs"), "s = s * 10 + 3; s");
            System.IO.File.WriteAllText(System.IO.Path.Combine(d, "notes.txt"), "not code");
            Assert.Equal(123, new SlimScript().Begin().AddDirectory(d).Build().Evaluate<int>());
            Assert.Equal(12, new SlimScript().Begin().AddDirectory(d, recursive: false).Add("end.cs", "s".AsSpan()).Build().Evaluate<int>());
            System.IO.File.WriteAllText(System.IO.Path.Combine(d, "sub", "c.cs"), "s = nope;");
            var e = Assert.Throws<SlimCsException>(() => new SlimScript().Begin().AddDirectory(d).Build());
            Assert.Equal("sub/c.cs", e.File);
        }
        finally { System.IO.Directory.Delete(d, true); }
    }

    [Fact]
    public void AddDirectoryOfAProject()
    {
        var dir = System.IO.Path.Combine(System.AppContext.BaseDirectory, "Projects", "SafeStbImageSharp");
        var engine = new SlimScript();
        engine.SetGlobal("n", 1); // the driver's parameter
        var p = engine.Begin().AddDirectory(dir).AddFile(System.IO.Path.Combine(dir, "driver.txt")).Build();
        Assert.Equal(3078749L, p.Evaluate<long>()); // the native result (bench Stb), as ProjectTests
    }
}
