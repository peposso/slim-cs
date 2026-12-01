using SlimCs;
using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using Xunit;

namespace SlimCs.Tests;

/// <summary>Fixes from the closure review's appendix: literal errors, static Compile locations, what the static caches keep.</summary>
public class ReviewFixTests
{
    [Theory]
    [InlineData("1e")]
    [InlineData("1.5e")]
    [InlineData("1e+")]
    [InlineData("1e30m")]
    [InlineData("var x = 2.5E-;")]
    public void BadLiteralsAreScriptErrors(string src)
    {
        Assert.Throws<SlimCsException>(() => SlimScript.Run(src));
        Assert.Throws<SlimCsException>(() => SlimScript.Compile<int, object>("n", src));
    }

    [Fact]
    public void StaticCompileErrorsHaveLineAndColumn()
    {
        var e = Assert.Throws<SlimCsException>(() => SlimScript.Compile<int, int>("n", "int a = 1;\nint b = a +;\nb"));
        Assert.Equal(2, e.Line);
        Assert.True(e.Column > 0);
        var l = Assert.Throws<SlimCsException>(() => SlimScript.Compile<int, int>("n", "int a = 1;\n  1e"));
        Assert.Equal(2, l.Line);
        Assert.Equal(3, l.Column);
    }

    [Fact]
    public void RelayFactoriesDoNotGrowPerEngine()
    {
        var f = typeof(ScriptRelays).GetField("Factories", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!;
        var list = (System.Collections.IList)f.GetValue(null)!;
        void Make() { var e = new SlimScript(); e.Namespaces.Add("SlimCs.Tests"); e.AddRelay<Shape, ShapeRelay>(o => new ShapeRelay(o)); }
        Make();
        int n;
        lock (list) n = list.Count;
        for (int i = 0; i < 50; i++) Make();
        lock (list) Assert.Equal(n, list.Count);
    }

    [Theory]
    [InlineData("1 + 2")]
    [InlineData("class Enemy { public int Hp; } var e = new Enemy { Hp = 3 }; e.Hp")]
    [InlineData("class Enemy { public int Hp; } var l = new List<Enemy> { new Enemy { Hp = 3 } }; l[0].Hp")]
    [InlineData("class Enemy { public int Hp; } var l = new List<Enemy> { new Enemy { Hp = 3 } }; var d = new Dictionary<string, Enemy>(); d[\"a\"] = l[0]; d[\"a\"].Hp")]
    public void GenericConstructionsDoNotKeepTheProgram(string src)
    {
        var weak = RunAndDrop(src);
        for (int i = 0; i < 3; i++) { GC.Collect(); GC.WaitForPendingFinalizers(); }
        Assert.False(weak.TryGetTarget(out _));
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static WeakReference<ScriptProgram> RunAndDrop(string src)
    {
        var p = new SlimScript().Parse(src);
        p.Run();
        return new WeakReference<ScriptProgram>(p);
    }
}
