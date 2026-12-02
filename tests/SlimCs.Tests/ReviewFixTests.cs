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

    [Theory]
    [InlineData("1 + 2")]
    [InlineData("class Enemy { public int Hp; } var e = new Enemy { Hp = 3 }; e.Hp")]
    [InlineData("class Enemy { public int Hp; } var l = new List<Enemy> { new Enemy { Hp = 3 } }; l[0].Hp")]
    [InlineData("class Enemy { public int Hp; } var l = new List<Enemy> { new Enemy { Hp = 3 } }; var d = new Dictionary<string, Enemy>(); d[\"a\"] = l[0]; d[\"a\"].Hp")]
    [InlineData("using System.Linq; class Enemy { public int Hp; } var l = new List<Enemy> { new Enemy { Hp = 3 } }; Func<int> Make(Enemy e) => () => e.Hp; l.Where(e => e.Hp > 0).Select(e => Make(e)()).Sum()")]
    [InlineData("struct P { public int X; } interface IHit { int Hit(); } class A : IHit { public P P; public int Hit() => P.X; } class B : A { } var xs = new IHit[] { new B { P = new P { X = 3 } } }; var d = new Dictionary<P, List<IHit>>(); d[new P()] = new List<IHit>(xs); d[new P()][0].Hit()")]
    [InlineData("class Node { public Node Next; public int V; } var q = new Queue<Node>(); q.Enqueue(new Node { V = 3 }); var hs = new HashSet<Node>(q); var arr = new Node[2][]; arr[0] = new[] { q.Peek() }; arr[0][0].V")]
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
    [Fact]
    public void DisposedProgramRefusesRunsAndDelegates()
    {
        var p = new SlimScript().Parse("class Enemy { public int Hp = 3; public int Hit() => Hp; } Func<int> Make(int k) { int c = k; return () => c++; } int Twice(int x) => x * 2; var counter = Make(5); Twice(2)");
        Assert.Equal(4, p.Run());
        var twice = p.Evaluate<Func<int, int>>("Twice")!;
        var counter = p.Evaluate<Func<int>>("counter")!;
        Assert.Equal(6, twice(3));
        Assert.Equal(5, counter());
        p.Dispose();
        p.Dispose(); // twice: nothing
        Assert.Throws<ObjectDisposedException>(() => p.Run());
        Assert.Throws<ObjectDisposedException>(() => p.Evaluate());
        Assert.Throws<ObjectDisposedException>(() => twice(3));
        Assert.Throws<ObjectDisposedException>(() => counter());
        Assert.Throws<ObjectDisposedException>(() => p.Evaluate<Func<int, int>>("Twice"));
        Assert.Throws<ObjectDisposedException>(() => p.Type("Enemy"));
        Assert.Throws<ObjectDisposedException>(() => p.Disassemble());
    }

    [Fact]
    public void DisposeDuringItsRunIsRefused()
    {
        var p = new SlimScript();
        ScriptProgram? prog = null;
        p.SetGlobal("dispose", (Action)(() => prog!.Dispose()));
        prog = p.Parse("dispose(); 1");
        var e = Assert.Throws<SlimCsException>(() => prog.Run()); // (host exceptions come wrapped, with the script's position)
        Assert.IsType<InvalidOperationException>(e.InnerException);
        prog.Dispose(); // after the run: fine
    }
}

/// <summary>Tests that count process-wide state (ScriptRelays.Factories): any other test may add to it, so they run alone.</summary>
[CollectionDefinition("serial", DisableParallelization = true)]
public class SerialCollection { }

[Collection("serial")]
public class GlobalStateTests
{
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
}
