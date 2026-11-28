using System;
using SlimCs;

namespace SlimCs.Tests;

/// <summary>Classes written in the script (ScriptObject.cs).</summary>
public class ClassTests
{
    const string Enemy = @"
class Enemy
{
    public string Name = ""slime"";
    public int Hp;
    public float Speed = 1.5f;
    public Enemy(int hp) { Hp = hp; }
    public void Damage(int d) { Hp -= d; if (Hp < 0) Hp = 0; }
    public bool Alive() => Hp > 0;
    public string Describe() => Name + "":"" + Hp;
}
";

    [Theory]
    [InlineData("var e = new Enemy(10); e.Damage(3); e.Hp", 7)]
    [InlineData("var e = new Enemy(10); e.Damage(30); e.Alive() ? 1 : 0", 0)]
    [InlineData("var e = new Enemy(5); e.Hp += 2; e.Hp++; e.Hp", 8)]
    [InlineData("var e = new Enemy(5); e.Name = \"orc\"; e.Describe().Length", 5)]
    [InlineData("var e = new Enemy(5); (int)(e.Speed * 10)", 15)]
    [InlineData("Enemy e = null; e == null ? 1 : 0", 1)]
    [InlineData("var a = new Enemy(1); var b = a; b.Hp = 9; a.Hp", 9)]
    [InlineData("int Total(Enemy x, Enemy y) => x.Hp + y.Hp; Total(new Enemy(2), new Enemy(3))", 5)]
    [InlineData("var list = new Enemy[3]; for (int i = 0; i < 3; i++) list[i] = new Enemy(i + 1); int s = 0; foreach (var x in list) s += x.Hp; s", 6)]
    public void Basics(string body, int expected) => Assert.Equal(expected, SlimScript.Run(Enemy + body));

    [Fact]
    public void ClassBelowItsUseAndNestedObjects()
    {
        const string src = @"
Node Make(int d) => d == 0 ? new Node(null, null) : new Node(Make(d - 1), Make(d - 1));
int Count(Node t) => t.L == null ? 1 : 1 + Count(t.L) + Count(t.R);
return Count(Make(4));
class Node
{
    public Node L, R;
    public Node(Node l, Node r) { L = l; R = r; }
}
";
        Assert.Equal(31, SlimScript.Run(src));
    }

    [Fact]
    public void MethodsCallEachOtherAndShadowing()
    {
        const string src = @"
class Counter
{
    int n;
    public void Add(int n) { this.n += n; }          // the parameter hides the field
    public void Twice(int k) { Add(k); Add(k); }      // a bare method call is this.Add
    public int Get() { int n = 100; return this.n + n; }
}
var c = new Counter(); c.Twice(4); c.Get()
";
        Assert.Equal(108, SlimScript.Run(src));
    }

    [Fact]
    public void HostApi()
    {
        var prog = new SlimScript().Parse(Enemy + "0");
        prog.Run(); // registers the methods
        var enemy = prog.Type("Enemy");
        var e = enemy.New(100);
        e.InvokeVoid("Damage", 30);
        Assert.Equal(70, e.Get<int>("Hp"));
        e.Set("Name", "boss");
        Assert.Equal("boss:70", e.Invoke<string>("Describe"));
        Assert.True(e.Invoke<bool>("Alive"));
        Assert.Throws<SlimCsException>(() => e.InvokeVoid("Nope"));
        Assert.Throws<SlimCsException>(() => e.Get<long>("Hp"));
    }

    [Theory]
    [InlineData("class A { public int X; } var a = new A(); a.Y", "Y")]
    [InlineData("class A { public int X; } class B { public int X; } A a = new B(); 0", "B")]
    [InlineData("class A { public static int X; } 0", "static")]
    public void Errors(string src, string part)
    {
        var ex = Assert.Throws<SlimCsException>(() => SlimScript.Run(src));
        Assert.Contains(part, ex.Message);
    }
}

public class ClassCtorTests
{
    [Theory]
    // simple constructors (expanded in place): parameters, literals, conversions, initializers
    [InlineData("class P { public float X; public long Y; public string S = \"s\"; public P(int x, int y) { X = x; Y = y; } } var p = new P(3, 4); (int)(p.X * 10) + (int)p.Y + p.S.Length", 35)]
    [InlineData("class P { public int A = 7; public P B; } var p = new P(); p.A + (p.B == null ? 1 : 0)", 8)]
    // arguments are evaluated before the object exists, left to right
    [InlineData("class P { public int A, B; public P(int a, int b) { A = a; B = b; } } int k = 1; var p = new P(k++, k++); p.A * 10 + p.B", 12)]
    // a constructor with logic: the general call
    [InlineData("class P { public int A; public P(int a) { if (a < 0) a = 0; A = a * 2; } } new P(-3).A + new P(4).A", 8)]
    public void Ctors(string src, int expected) => Assert.Equal(expected, SlimScript.Run(src));
}

/// <summary>Fields beyond the inline ones of ScriptObject (4 references, 32 value bytes) go to the overflow arrays.</summary>
public class ClassLayoutTests
{
    const string Big = @"
class Big
{
    public string A = ""a"", B = ""bb"", C = ""ccc"", D = ""dddd"", E = ""eeeee"", F = ""ffffff"";
    public long X1 = 1, X2 = 2, X3 = 3, X4 = 4, X5 = 5, X6 = 6;
    public double D1 = 0.5;
    public bool Flag = true;
    public int Sum() => A.Length + B.Length + C.Length + D.Length + E.Length + F.Length + (int)(X1 + X2 + X3 + X4 + X5 + X6) + (int)(D1 * 2) + (Flag ? 100 : 0);
}
";

    [Fact]
    public void OverflowFields()
    {
        Assert.Equal(21 + 21 + 1 + 100, SlimScript.Run(Big + "new Big().Sum()"));
        Assert.Equal(1000 + 7 + 20 + 7, SlimScript.Run(Big + "var b = new Big(); b.F = \"1234567\"; b.X6 = 1000; b.X1 += 6; b.Flag = false; b.F.Length + (int)b.X6 + (int)b.X1 + (b.Flag ? 1 : 0) + b.E.Length * 4"));
    }

    [Fact]
    public void OverflowFieldsFromHost()
    {
        var prog = new SlimScript().Parse(Big + "0");
        prog.Run();
        var b = prog.Type("Big").New();
        b.Set("F", "x");
        b.Set("X6", 100L);
        b.Set("Flag", false);
        Assert.Equal("x", b.Get<string>("F"));
        Assert.Equal(100L, b.Get<long>("X6"));
        Assert.Equal(0.5, b.Get<double>("D1"));
        Assert.Equal(16 + (1 + 2 + 3 + 4 + 5 + 100) + 1, b.Invoke<int>("Sum"));
    }
}
