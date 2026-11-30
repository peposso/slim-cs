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

    [Fact]
    public void ReadmeFunctionsAndTypes()
    {
        var engine = new SlimScript();
        var p1 = engine.Parse(@"
int Score(int hits, int combo) => hits * 100 + combo * 10;
int best = Score(5, 1);
");
        Assert.Equal(320, p1.Evaluate<Func<int, int, int>>("Score")!(3, 2));
        Assert.Equal(510, p1.Evaluate<int>("best"));

        var p = engine.Parse(@"
class Enemy
{
    public int Hp;
    public Enemy(int hp) { Hp = hp; }
    public int Damage(int x) { Hp -= x; return Hp; }
}
");
        p.Run();
        var enemy = p.Type("Enemy");
        var e = enemy.New(100);
        Assert.Equal(70, e.Invoke<int, int>("Damage", 30));
        Assert.Equal(70, e.Get<int>("Hp"));
        Func<ScriptObject, int, int> damage = enemy.Func<int, int>("Damage");
        Assert.Equal(60, damage(e, 10));
    }

    [Fact]
    public void EvaluateByName()
    {
        var p = new SlimScript().Parse(@"
int n = 3; long big = 1L << 40; double d = 1.5; bool ok = true; string s = ""hi""; System.Numerics.Vector2 v = new System.Numerics.Vector2(1, 2);
int[] arr = { 1, 2 }; int? opt = 7; var list = new System.Collections.Generic.List<int> { 4 };
int Twice(int x) => x * 2;
Func<int, int> add = x => x + n;
n = 10;
");
        Assert.Equal(10, p.Evaluate<int>("n"));
        Assert.Equal(1L << 40, p.Evaluate<long>("big"));
        Assert.Equal(1.5, p.Evaluate<double>("d"));
        Assert.True(p.Evaluate<bool>("ok"));
        Assert.Equal("hi", p.Evaluate<string>("s"));
        Assert.Equal(new System.Numerics.Vector2(1, 2), p.Evaluate<System.Numerics.Vector2>("v"));
        Assert.Equal(new[] { 1, 2 }, p.Evaluate<int[]>("arr"));
        Assert.Equal(7, p.Evaluate<int?>("opt"));
        Assert.Equal(4, p.Evaluate<System.Collections.Generic.List<int>>("list")![0]);
        Assert.Equal(10.0, p.Evaluate<double>("n")); // converted
        Assert.Equal(8, p.Evaluate<Func<int, int>>("Twice")!(4));
        Assert.Equal(11, p.Evaluate<Func<int, int>>("add")!(1));
        Assert.Throws<SlimCsException>(() => p.Evaluate<int>("nope"));
    }

    [Theory]
    [InlineData("class A { public int X; } var a = new A(); a.Y", "Y")]
    [InlineData("class A { public int X; } class B { public int X; } A a = new B(); 0", "B")]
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

public class ClassPropertyTests
{
    const string Box = @"
class Box
{
    public int W { get; set; } = 2;
    public int H { get; set; }
    public int Area => W * H;
    int _d;
    public int Depth { get { return _d; } set { _d = value < 0 ? 0 : value; } }
    public Box(int h) { H = h; }
}
";

    [Theory]
    [InlineData("var b = new Box(3); b.Area", 6)]
    [InlineData("var b = new Box(3); b.W = 5; b.H += 1; b.Area", 20)]
    [InlineData("var b = new Box(1); b.Depth = -4; b.Depth", 0)]
    [InlineData("var b = new Box(1); b.Depth = 7; b.Depth++; b.Depth", 8)]
    public void Properties(string body, int expected) => Assert.Equal(expected, SlimScript.Run(Box + body));

    [Fact]
    public void ReadOnlyProperty()
    {
        var ex = Assert.Throws<SlimCsException>(() => SlimScript.Run(Box + "var b = new Box(1); b.Area = 3; 0"));
        Assert.Contains("Area", ex.Message);
    }

    [Fact]
    public void PropertiesAndHandlesFromHost()
    {
        var prog = new SlimScript().Parse(Box + "0");
        prog.Run();
        var box = prog.Type("Box");
        var b = box.New(4);
        Assert.Equal(8, b.Get<int>("Area"));
        b.Set("Depth", -1);
        Assert.Equal(0, b.Get<int>("Depth"));
        var area = box.Func<int>("get_Area");
        var w = box.Field<int>("W");
        w.Set(b, 10);
        Assert.Equal(40, area(b));
        Assert.Equal(10, w.Get(b));
    }
}

/// <summary>`=> expr` functions that only read their parameters are compiled in place at each call.</summary>
public class InlineTests
{
    [Theory]
    [InlineData("int Sq(int x) => x * x; int x = 3; Sq(x + 1) + Sq(2)", 20)]
    // a caller variable with the parameter's name, and one the body must not see
    [InlineData("int F(int a) => a + 1; int a = 10; int b = 5; F(b) * 100 + a", 610)]
    // arguments run once, in order
    [InlineData("int G(int p, int q) => p * 10 + q; int k = 1; G(k++, k++) * 100 + k", 1203)]
    // two inlined calls in one expression keep their temps apart
    [InlineData("int A(int x, int y) => x + y; int M(int x, int y) => x * y; A(2, 3) + M(4, 5) + A(M(1, 2), 3)", 30)]
    // recursion / calls: not inlined, still right
    [InlineData("int Fact(int n) => n <= 1 ? 1 : n * Fact(n - 1); Fact(5)", 120)]
    [InlineData("class V { public float X, Y; public V(float x, float y) { X = x; Y = y; } public float Dot(V o) => X * o.X + Y * o.Y; } var a = new V(1, 2); (int)a.Dot(new V(3, 4))", 11)]
    public void Inlined(string src, int expected) => Assert.Equal(expected, SlimScript.Run(src));
}

/// <summary>Constructs QoiSharp needed: default parameters, overloads, `T[] a = { }`, ranges, value patterns, spans, 8 parameters.</summary>
public class OssConstructTests
{
    [Theory]
    [InlineData("int F(int a, int b = 10) => a + b; F(1) * 100 + F(1, 2)", 1103)]
    [InlineData("class P { public int V; public P(int v = 7) { V = v; } } new P().V * 10 + new P(3).V", 73)]
    [InlineData("int G(int x) => 1; int G(string s) => 2; int G(int x, int y) => 3; G(5) * 100 + G(\"a\") * 10 + G(1, 2)", 123)]
    [InlineData("int[] a = { 1, 2, 3 }; a[0] + a[2] * 10", 31)]
    [InlineData("class C { public static readonly int[] T = { 4, 5 }; } C.T[1]", 5)]
    [InlineData("var a = new int[] { 1, 2, 3, 4, 5 }; var b = a[1..3]; var c = a[..2]; var d = a[3..]; b.Length * 1000 + b[0] * 100 + c[1] * 10 + d[1]", 2225)]
    [InlineData("var s = \"hello\"[1..4]; s.Length", 3)]
    [InlineData("int x = 3; (x is 3 ? 1 : 0) + (x is not 3 and not 4 ? 10 : 0) + (x is > -3 and < 5 ? 100 : 0) + (x is < 0 or > 2 ? 1000 : 0)", 1101)]
    [InlineData("int H(System.ReadOnlySpan<char> c) => c[0] + c.Length; H(\"ab\".AsSpan())", 99)]
    [InlineData("int S(int a, int b, int c, int d, int e, int f, int g, int h) => a + b + c + d + e + f + g + h * 10; S(1, 1, 1, 1, 1, 1, 1, 2)", 27)]
    public void Construct(string src, int expected) => Assert.Equal(expected, SlimScript.Run(src));

    [Fact]
    public void ExceptionSubclass_IsItsBase()
    {
        const string src = "class E : InvalidOperationException { public E(string m) : base(m) { } }\nstring r = \"\";\ntry { throw new E(\"boom\"); } catch (E e) { r = e.Message; }\nreturn r;";
        Assert.Equal("boom", SlimScript.Run(src));
    }
}

/// <summary>Spans are (array or string, start, length) locals: slicing does not copy, writes reach the array.</summary>
public class SpanTests
{
    [Theory]
    [InlineData("var a = new int[] { 1, 2, 3, 4, 5 }; Span<int> s = a; s[1] = 20; a[1]", 20)]
    [InlineData("var a = new int[] { 1, 2, 3, 4, 5 }; var s = a.AsSpan(1, 3); s[0] = 9; a[1] * 10 + s.Length", 93)]
    [InlineData("var a = new int[] { 1, 2, 3, 4, 5 }; var s = a.AsSpan().Slice(2); s.Length * 10 + s[0]", 33)]
    [InlineData("var a = new int[] { 1, 2, 3, 4, 5 }; Span<int> s = a; var t = s[1..4]; t[2] = 7; a[3] * 10 + t.Length", 73)]
    [InlineData("var a = new int[] { 1, 2, 3, 4, 5 }; Span<int> s = a; s = s.Slice(1); s = s.Slice(1); s[0] * 10 + s.Length", 33)]
    [InlineData("var a = new int[] { 1, 2, 3, 4, 5 }; Span<int> s = a; s[1] += 5; s[1]++; a[1]", 8)]
    [InlineData("int Sum(ReadOnlySpan<int> v) { int t = 0; for (int i = 0; i < v.Length; i++) t += v[i]; return t; } var a = new int[] { 1, 2, 3, 4, 5 }; Sum(a) * 100 + Sum(a.AsSpan(3))", 1509)]
    [InlineData("void Fill(Span<byte> d, byte v) { for (int i = 0; i < d.Length; i++) d[i] = v; } var a = new byte[6]; Fill(a.AsSpan(2, 3), 7); a[1] + a[2] + a[4] * 10 + a[5]", 77)]
    [InlineData("int H(ReadOnlySpan<char> c) => c[0] + c.Length; H(\"ab\".AsSpan()) * 1000 + H(\"xyz\".AsSpan(1))", 99123)]
    [InlineData("int L(ReadOnlySpan<int> v) => v.Length; int L2(ReadOnlySpan<int> v) => L(v.Slice(1)); L2(new int[] { 1, 2, 3 })", 2)]
    [InlineData("var a = new int[] { 1, 2, 3 }; var c = a.AsSpan(1).ToArray(); c[0] = 50; a[1] * 10 + c.Length", 22)]
    [InlineData("var a = new int[] { 1, 2, 3 }; Span<int> s = a; int t = 0; foreach (var x in s) t += x; t", 6)]
    public void Span(string src, int expected) => Assert.Equal(expected, SlimScript.Run(src));

    [Fact]
    public void SpanIndex_OutOfSliceThrows()
    {
        var f = SlimScript.Compile<int, int>("i", "var a = new int[] { 1, 2, 3, 4, 5 }; var s = a.AsSpan(1, 2); return s[i];");
        Assert.Equal(3, f(1));
        Assert.Throws<System.IndexOutOfRangeException>(() => f(2));
        Assert.Throws<System.IndexOutOfRangeException>(() => f(-1));
    }
}

public class SpanMoreTests
{
    [Theory]
    [InlineData("class B { public int T; public B(ReadOnlySpan<int> v) { for (int i = 0; i < v.Length; i++) T += v[i]; } public int Add(ReadOnlySpan<int> v) => T + v.Length; } var a = new int[] { 1, 2, 3 }; var b = new B(a.AsSpan(1)); b.T * 10 + b.Add(a)", 58)]
    [InlineData("var a = new int[] { 1, 2, 3, 4 }; var s = a.AsSpan(1); s.Slice(1, 2).Length * 10 + s[2..][0]", 24)]
    public void Span(string src, int expected) => Assert.Equal(expected, SlimScript.Run(src));

    [Theory]
    [InlineData("a.AsSpan(5)")]
    [InlineData("a.AsSpan(1, 4)")]
    [InlineData("a.AsSpan(1).Slice(1, 3)")]
    [InlineData("a.AsSpan(1)[2..5]")]
    [InlineData("a.AsSpan(-1)")]
    public void Slice_OutOfRangeThrows(string slice)
    {
        var f = SlimScript.Compile<int, int>("n", "var a = new int[] { 1, 2, 3, 4 }; var s = " + slice + "; return s.Length;");
        Assert.Throws<System.ArgumentOutOfRangeException>(() => f(0));
    }
}

/// <summary>a[p++] reads / writes with p itself, then steps p (no copy of the old p).</summary>
public class IndexStepTests
{
    [Theory]
    [InlineData("var a = new int[] { 5, 6, 7 }; int p = 0; int x = a[p++]; int y = a[p++]; x * 100 + y * 10 + p", 562)]
    [InlineData("var a = new byte[] { 5, 6, 7 }; int p = 2; int x = a[p--]; x * 10 + p", 71)]
    [InlineData("var a = new int[4]; int p = 0; a[p++] = 3; a[p++] = p; a[p++] = 9; a[0] * 100 + a[1] * 10 + a[2] + p * 1000", 3329)]
    [InlineData("var a = new int[] { 1, 2, 3 }; var b = new int[3]; int p = 0; b[p++] = a[p]; b[p++] = a[2]; b[0] * 10 + b[1] + p * 100", 223)]
    [InlineData("var a = new int[] { 1, 2, 3 }; int p = 0; p = a[p++]; p", 1)]
    public void Step(string src, int expected) => Assert.Equal(expected, SlimScript.Run(src));
}

/// <summary>Constructs BigGustave needed.</summary>
public class OssConstruct2Tests
{
    [Theory]
    [InlineData("(int x, int y) P(int a) => (a, a * 2); var p = P(3); p.x * 10 + p.y", 36)]
    [InlineData("(byte, int) Q() => ((byte)7, 2); var (a, b) = Q(); a * 10 + b", 72)]
    [InlineData("using System.Collections.Generic; var l = new List<(string k, int v)>(); l.Add((\"a\", 5)); l[0].v", 5)]
    [InlineData("readonly struct S { public int A { get; } public S(int a) { A = a; } } var s = new S(4); s.A", 4)]
    [InlineData("class P { public int V; public P() : this(5) { } public P(int v) { V = v; } public P(int a, int b) { V = a * b; } } new P().V * 100 + new P(2).V * 10 + new P(2, 3).V", 526)]
    [InlineData("class P { public int V = 1; public int W; public P() { W = 2; } public P(int w) { W = w; } } var a = new P(); var b = new P(7); a.V + a.W * 10 + b.V * 100 + b.W * 1000", 7121)]
    [InlineData("bool T(int a, out int r) { r = a * 2; return a > 0; } int z = 0; if (T(4, out var q)) z = q; T(1, out z); z * 100 + q", 208)]
    [InlineData("void Inc(ref int x) { x++; } int v = 5; Inc(ref v); Inc(ref v); v", 7)]
    [InlineData("class C { public int A { get; set; } public int B { get; set; } } var c = new C { A = 2, B = 3 }; c.A * 10 + c.B", 23)]
    [InlineData("static class K { public static readonly int[] T; static K() { T = new int[3]; for (int i = 0; i < 3; i++) T[i] = i * i; } } K.T[2]", 4)]
    [InlineData("int H(int x) { unchecked { return x * 3; } } const int k = 2; H(k) + unchecked(k + 1)", 9)]
    [InlineData("[System.Flags] enum F { A = 1, B = 2 } var f = F.A | F.B; f.HasFlag(F.B) ? 1 : 0", 1)]
    [InlineData("interface IV { int Get(); } int U(IV v) => v == null ? 3 : 0; U(null)", 3)]
    public void Construct(string src, int expected) => Assert.Equal(expected, SlimScript.Run(src));

    [Fact]
    public void ThrowExpression()
    {
        var f = SlimScript.Compile<string, string>("s", "string r = s ?? throw new ArgumentNullException(\"s\"); return r;");
        Assert.Equal("a", f("a"));
        Assert.Throws<System.ArgumentNullException>(() => f(null!));
    }
}

public class PreprocessorTests
{
    [Theory]
    [InlineData("int x = 1;\n#if FOO\nx = 2;\n#else\nx = 3;\n#endif\nx", 3)]
    [InlineData("int x = 1;\n#if !FOO\nx = 2;\n#elif BAR\nx = 3;\n#endif\nx", 2)]
    [InlineData("int x = 1;\n#if FOO\n#if BAR\nx = 9;\n#endif\nx = 8;\n#elif true && !BAR\nx = 4;\n#else\nx = 5;\n#endif\nx", 4)]
    [InlineData("#region a\nint x = 7;\n#endregion\n#pragma warning disable CS1\nx", 7)]
    [InlineData("int x = 1;\n  #if true // a comment\nx = 6;\n#endif // another\nx", 6)]
    public void If(string src, int expected) => Assert.Equal(expected, SlimScript.Run(src));

    [Theory]
    [InlineData("#foo\n1", "プリプロセッサ指令 #foo は使えません")]
    [InlineData("#error stop here // why\n1", "#error stop here")]
    [InlineData("#if (true\n#endif\n1", "#if の式に ')' が必要です")]
    [InlineData("#define X\n1", "#define / #undef は使えません")]
    public void Errors(string src, string message) => Assert.Contains(message, Assert.Throws<SlimCsException>(() => SlimScript.Run(src)).Message);
}

/// <summary>Mutable script structs: a box per variable, copied where C# copies the value.</summary>
public class StructTests
{
    [Theory]
    [InlineData("struct P { public int X; } var a = new P(); a.X = 1; var b = a; b.X = 2; a.X * 10 + b.X", 12)]
    [InlineData("struct P { public int X; } P a; a.X = 3; a.X", 3)]
    [InlineData("struct P { public int X; public void Inc() { X++; } } var a = new P(); a.Inc(); a.Inc(); a.X", 2)]
    [InlineData("struct P { public int X; } void Set(P p) { p.X = 9; } var a = new P(); Set(a); a.X", 0)]
    [InlineData("struct P { public int X; } P Make(int v) { var p = new P(); p.X = v; return p; } var a = Make(4); var b = a; a.X++; a.X * 10 + b.X", 54)]
    [InlineData("struct P { public int X; } class C { public P F; } var c = new C(); c.F.X = 5; var p = c.F; p.X = 1; c.F.X * 10 + p.X", 51)]
    [InlineData("struct P { public int X; } var arr = new P[3]; arr[1].X = 7; var q = arr[1]; q.X = 1; arr[1].X * 10 + q.X + arr[0].X", 71)]
    [InlineData("struct In { public int V; } struct Out { public In I; public int W; } var a = new Out(); a.I.V = 2; var b = a; b.I.V = 3; a.I.V * 10 + b.I.V", 23)]
    [InlineData("struct P { public int[] A; public int O; public P(int[] a, int o) { A = a; O = o; } public int Get() { return A[O++]; } } var p = new P(new int[] { 4, 5, 6 }, 0); var q = p; p.Get(); p.Get() * 100 + q.Get() * 10 + p.O", 542)]
    // shared boxes must not show: the source changed in place after the copy, a callee changing its parameter
    [InlineData("struct P { public int X; } var a = new P(); a.X = 1; var b = a; a.X = 5; b.X * 10 + a.X", 15)]
    [InlineData("struct P { public int X; public void Set(int v) { X = v; } } var a = new P(); var b = a; a.Set(4); b.X * 10 + a.X", 4)]
    [InlineData("struct P { public int X; } int Peek(P p) => p.X; void Poke(P p) { p.X = 8; } var a = new P(); a.X = 3; Poke(a); Peek(a)", 3)]
    [InlineData("struct P { public int X; } var arr = new P[2]; var e = arr[0]; arr[0].X = 6; e.X * 10 + arr[0].X", 6)]
    public void Value(string src, int expected) => Assert.Equal(expected, SlimScript.Run(src));
}

/// <summary>Script class inheritance (fields and methods; calls are not virtual).</summary>
public class InheritTests
{
    [Theory]
    [InlineData("class A { protected int x = 1; public int Get() { return x * 10; } } class B : A { public int y = 2; public int Sum() { return Get() + y; } } new B().Sum()", 12)]
    [InlineData("class A { public int V; public A(int v) { V = v; } } class B : A { public int W; public B(int v) : base(v * 2) { W = V + 1; } } var b = new B(3); b.V * 10 + b.W", 67)]
    [InlineData("class B : A { public int Two() => One() * 2; } class A { public int One() => 1; public static int K() => 5; } new B().Two() + A.K()", 7)]
    [InlineData("class A { public int V = 4; } class B : A { } int F(A a) => a.V; F(new B())", 4)]
    [InlineData("class A { public static int S(int x) => x + 1; } class B : A { public int G() => S(2); } new B().G()", 3)]
    public void Inherit(string src, int expected) => Assert.Equal(expected, SlimScript.Run(src));
}

/// <summary>Small `{ ... }` functions compiled in place at their calls.</summary>
public class BlockInlineTests
{
    [Theory]
    [InlineData("int Clamp(int v, int lo, int hi) { if (v < lo) return lo; if (v > hi) return hi; return v; } Clamp(5, 0, 3) * 100 + Clamp(-2, 0, 3) * 10 + Clamp(2, 0, 3)", 302)]
    [InlineData("int Sum(int n) { int t = 0; while (n > 0) { t += n; n--; } return t; } int n = 4; Sum(n) * 10 + n", 104)]
    [InlineData("int A(int x) { int y = x * 2; return y + 1; } int B(int x) { int y = A(x); return y * 10; } int y = 7; B(y) + y", 157)]
    [InlineData("int k = 0; void Bump(int by) { if (by == 0) return; k += by; } Bump(2); Bump(0); Bump(3); k", 5)]
    [InlineData("int F(int x) { return x + 1; } int t = 0; for (int i = 0; i < 3; i++) t += F(i) * F(i + 1); t", 20)]
    [InlineData("class C { int v = 3; public int Get() { if (v > 2) return v * 2; return v; } } var c = new C(); c.Get() + c.Get()", 12)]
    public void Inline(string src, int expected) => Assert.Equal(expected, SlimScript.Run(src));
}

/// <summary>virtual / override / abstract: calls go by the object's class.</summary>
public class VirtualTests
{
    [Theory]
    [InlineData("class A { public virtual int F() => 1; } class B : A { public override int F() => 2; } A x = new B(); A y = new A(); x.F() * 10 + y.F()", 21)]
    [InlineData("class A { public virtual int F() => 1; public int G() => F() * 10; } class B : A { public override int F() => 3; } new B().G() + new A().G()", 40)]
    [InlineData("abstract class S { public abstract int Area(); public int Twice() => Area() * 2; } class Q : S { int s = 3; public override int Area() => s * s; } class R : S { public override int Area() => 5; } int t = 0; foreach (var v in new S[] { new Q(), new R() }) t = t * 100 + v.Twice(); t", 1810)]
    [InlineData("class A { public virtual int F() => 1; } class B : A { public override int F() => 2; } class C : B { } A x = new C(); x.F()", 2)]
    [InlineData("class A { public virtual void Add(List<int> l) { l.Add(1); } } class B : A { public override void Add(List<int> l) { l.Add(2); } } var l = new List<int>(); A a = new B(); a.Add(l); new A().Add(l); l[0] * 10 + l[1]", 21)]
    [InlineData("class A { public virtual int F() => 1; } class B : A { public override int F() => base.F() + 10; } class C : B { public override int F() => base.F() * 2; } A x = new C(); x.F()", 22)]
    [InlineData("class A { int v = 4; public virtual int F(int k) { return v * k; } } class B : A { public override int F(int k) { int r = base.F(k); return r + 1; } } A x = new B(); x.F(3)", 13)]
    [InlineData("class A { public int G() => 7; } class B : A { public int H() => base.G() + 1; } new B().H()", 8)]
    public void Virtual(string src, int expected) => Assert.Equal(expected, SlimScript.Run("using System.Collections.Generic;\n" + src));
}

/// <summary>for loops: int locals read as long hoisted out of the loop; a[(int)j] uses j's slot.</summary>
public class WidenTests
{
    [Theory]
    [InlineData("int n = 20, k = 3; long s = 0; for (long j = 0; j < n; j += k) s += j; return (int)s;", 63)]
    [InlineData("int n = 20, k = 1; long s = 0; for (long j = 0; j < n; j += k) { s += j; k++; } return (int)s;", 30)]
    [InlineData("int n = 10; long s = 0; for (long j = 0; j < n; j++) { s += j; if (j == 3) n = 5; } return (int)s;", 10)]
    [InlineData("var a = new int[10]; for (long j = 0; j < 10; j++) a[(int)j] = (int)j * 2; return a[9] + a[(int)(4L + 0)];", 26)]
    [InlineData("var a = new int[4]; long j = (1L << 32) + 2; a[(int)j] = 7; return a[2];", 7)]
    [InlineData("uint x = 7; for (int i = 0; i < 5; i++) x = x * 1664525 + 1013904223; return (int)(x >> 1);", 105959367)]
    [InlineData("int a = 3, b = 4, c = 5; return c + a * b;", 17)]
    [InlineData("var a = new[] { 1, 5, 2, 8 }; int i = 0, n = 0; while (a[i] < 6) i++; int j = 3; while (4 > a[j]) j--; while (a[n] > 0 && n < 3) n++; return i * 100 + j * 10 + n;", 333)]
    [InlineData("var a = new[] { 1, 2 }; int i = 0; try { while (a[i] < 9) i++; } catch (System.IndexOutOfRangeException) { return 42; } return 0;", 42)]
    [InlineData("var a = new int[3]; int n = 0; for (int i = 0; i < a.Length; i++) { n++; if (i == 1) a = new int[5]; } return n;", 5)]
    [InlineData("string s = \"abcd\"; int t = 0; for (int k = 0; k < s.Length; k++) t += s[k] - 'a'; return t;", 6)]
    [InlineData("int[] a = null; try { for (int i = 0; i < a.Length; i++) { } } catch (System.NullReferenceException) { return 9; } return 0;", 9)]
    [InlineData("class P { public int Off = 5; } var p = new P(); int i = 2; int r = p.Off + i; r = 10 + p.Off + r; P q = null; try { r += q.Off + i; } catch (System.NullReferenceException) { r += 100; } return r;", 122)]
    public void Widen(string src, int expected) => Assert.Equal(expected, SlimScript.Run(src));
}

/// <summary>Struct boxes reused for x = new T(..) / x = F(..) (Compiler.Recycle, return boxes): no value leaks into another variable.</summary>
public class RecycleTests
{
    const string P = "struct P { public int[] A; public int O; public P(int[] a, int o) { A = a; O = o; } public static P operator +(P p, int k) { return new P(p.A) { O = p.O + k }; } public static P operator -(P p, int k) { return p + -k; } public P(int[] a) { A = a; O = 0; } public int Get() => A[O]; }\n";

    [Theory]
    // in a function: x = x + k in a loop, copies taken on the way keep their values
    [InlineData("int F() { var a = new int[] { 1, 2, 3, 4, 5 }; var p = new P(a, 0); var saved = p; int s = 0; for (int i = 0; i < 4; i++) { p = p + 1; s = s * 10 + p.Get(); if (i == 1) saved = p; } return s * 10 + saved.Get(); } return F();", 23453)]
    // copies into an array
    [InlineData("int F() { var a = new int[] { 1, 2, 3, 4, 5 }; var p = new P(a, 0); var arr = new P[3]; for (int i = 0; i < 3; i++) { arr[i] = p; p = p + 1; } return arr[0].O * 100 + arr[1].O * 10 + arr[2].O + p.O * 1000; } return F();", 3012)]
    // declared in a loop (fixed slot), kept in an outer variable
    [InlineData("int F() { var a = new int[] { 7, 8, 9 }; P keep = new P(a, 0); int s = 0; for (int i = 0; i < 3; i++) { var q = new P(a, i); if (i == 1) keep = q; s += q.Get(); } return s * 10 + keep.Get(); } return F();", 248)]
    // the return box passed on (operator - calls operator +), and a recursive function making its value after the recursive call
    [InlineData("P G(P p, int d) { if (d == 0) return p - 1; var r = G(p + 2, d - 1); return new P(r.A, r.O + 1); } int F() { var a = new int[20]; for (int i = 0; i < 20; i++) a[i] = i; var x = new P(a, 0); var y = x; x = G(x, 3); y = y + 1; return x.Get() * 100 + y.Get(); } return F();", 801)]
    // top level, and a variable a lambda reads (not recycled)
    [InlineData("var a = new int[] { 1, 2, 3, 4 }; var p = new P(a, 0); var q = p; for (int i = 0; i < 3; i++) p = p + 1; System.Func<int> f = () => q.Get(); q = q + 1; return p.Get() * 100 + q.Get() * 10 + f();", 422)]
    // an argument new T(..) in a call site's box; a recursive run of the site makes its own; x++ through operator ++
    [InlineData("int Depth(P p, int d) => d == 0 ? p.Get() : Depth(new P(p.A, p.O + 1), d - 1) * 10 + p.Get(); int F() { var a = new int[] { 1, 2, 3, 4, 5 }; int s = 0; for (int k = 0; k < 2; k++) s += Depth(new P(a, k), 2); return s; } return F();", 753)]
    [InlineData("struct Q { public int[] A; public int O; public static Q operator ++(Q q) { var r = new Q(); r.A = q.A; r.O = q.O + 1; return r; } } int F() { var a = new int[] { 5, 6, 7 }; var q = new Q(); q.A = a; var keep = q; int s = 0; for (int i = 0; i < 3; i++) { s = s * 10 + q.A[q.O]; q++; } return s * 10 + keep.O; } return F();", 5670)]
    // o.A[o.O + x] of a byte[] field: one op (LdOFElemU8); its range / null checks
    [InlineData("class B { public byte[] A; public int O; public int At(int i) => A[O + i]; } int F() { var b = new B(); b.A = new byte[] { 1, 2, 3, 250 }; b.O = 1; int s = b.At(2) + b.At(0) * 1000; try { b.At(3); } catch (System.IndexOutOfRangeException) { s += 7; } b.A = null; try { b.At(0); } catch (System.NullReferenceException) { s += 70; } return s; } return F();", 2327)]
    // a constructor that only chains (new C(null) keeps the overload C# picks), indexer / constructor block bodies inlined
    [InlineData("struct Q { public int[] A; public int O; public Q(Q q, int o) { A = q.A; O = q.O + o + 100; } public Q(int[] a, int o) { A = a; O = o; } public Q(int[] a) : this(a, 0) { } public int this[int i] { get { return A == null ? -1 : A[O + i]; } set { A[O + i] = value; } } } int F() { var a = new int[] { 1, 2, 3 }; var q = new Q(a); q[1] = 9; var z = new Q(null); var r = new Q(q, 1); return q[1] * 1000 + (z[0] == -1 ? 100 : 0) + r.O; } return F();", 9201)]
    public void Recycle(string src, int expected) => Assert.Equal(expected, SlimScript.Run(P + src));
}

/// <summary>Structs of unmanaged fields held as their bytes (BitsN): value slots, BitsN[] arrays, copies are moves.</summary>
public class ValueStructTests
{
    const string Px = "struct Px { public byte R; public byte G; public bool Gray; public Px(byte r, byte g) { R = r; G = g; Gray = false; } public Px(byte v) : this(v, v) { Gray = true; } public int Sum() => R + G; public override string ToString() => $\"({R},{G})\"; }\n";

    [Theory]
    [InlineData("var a = new Px[4]; for (int i = 0; i < 4; i++) a[i] = new Px((byte)i, (byte)(i * 2)); var p = a[3]; var q = p; q = new Px(9, 9); long s = p.Sum() * 1000 + q.Sum(); foreach (var e in a) s += e.R * 100000; return s;", 609018L)]
    [InlineData("var p = new Px(4); var q = p; q.R = 1; return (p.Gray ? 1000L : 0) + p.R * 10 + q.R;", 1041L)]
    [InlineData("Px Mk(int i) => new Px((byte)i, 1); long t = 0; for (int i = 0; i < 5; i++) { var p = Mk(i); t = t * 10 + p.R; } return t;", 1234L)]
    [InlineData("Px d = default; var a = new Px[2]; a[1].R = 7; return (long)(d.R + a[0].R * 10 + a[1].R * 100 + (a[0].Gray ? 1 : 0));", 700L)]
    [InlineData("var p = new Px(3, 4); return p.ToString() == \"(3,4)\" ? 1L : 0L;", 1L)]
    [InlineData("readonly struct V { public readonly int X, Y; public V(int x, int y) { X = x; Y = y; } public static V operator +(V a, V b) => new V(a.X + b.X, a.Y + b.Y); } var s = new V(0, 0); for (int i = 1; i <= 4; i++) s = s + new V(i, i * 10); return s.X * 1000L + s.Y;", 10100L)]
    // 1 / 2 / 4 / 8 bytes: byte / ushort / int / long (arrays of them; a byte-sized value in an int slot reads its low byte only)
    [InlineData("struct B { public byte V; } var a = new B[3]; a[1].V = 200; var b = a[1]; b.V += 100; return (long)(a[1].V * 1000 + b.V);", 200044L)]
    [InlineData("struct H { public byte L, Hi; } var h = new H(); h.Hi = 2; h.L = 1; var a = new H[2]; a[0] = h; return (long)(a[0].Hi * 10 + a[0].L + a[1].L);", 21L)]
    [InlineData("struct I { public short A; public bool F; } var a = new I[2]; a[1].A = -5; a[1].F = true; I c = a[1]; return (long)(c.A * 10 + (c.F ? 1 : 0) + (a[0].F ? 100 : 0));", -49L)]
    [InlineData("struct L { public int X; public float Y; } L p = default; p.X = 7; p.Y = 1.5f; var a = new L[] { p, p }; a[1].Y *= 2; return (long)(a[0].X + a[0].Y * 10 + a[1].Y * 100);", 322L)]
    [InlineData("struct L { public int X; public int Y; } object o = new L { X = 3, Y = 4 }; var q = (L)o; return (long)(q.X * 10 + q.Y);", 34L)]
    public void Value(string src, long expected) => Assert.Equal(expected, SlimScript.Run(Px + src));

    // host generics of script classes / structs keep the script type (members declared with T)
    [Theory]
    [InlineData("class E { public int Hp; } var l = new System.Collections.Generic.List<E>(); l.Add(new E { Hp = 3 }); l.Add(new E { Hp = 4 }); long s = l[1].Hp; foreach (var e in l) s += e.Hp * 10; return s;", 74L)]
    [InlineData("struct P { public int X; } var d = new System.Collections.Generic.Dictionary<int, P>(); var p = new P(); p.X = 5; d[1] = p; d.TryGetValue(1, out var q); return (long)(d[1].X * 10 + q.X);", 55L)]
    [InlineData("struct P { public int X; } var l = new System.Collections.Generic.List<P>(); for (int i = 0; i < 4; i++) { var p = new P(); p.X = i; l.Add(p); } return (long)l.ToArray()[3].X + l[2].X * 10;", 23L)]
    [InlineData("using System.Linq; class E { public int Hp; } var l = new System.Collections.Generic.List<E>(); for (int i = 0; i < 5; i++) l.Add(new E { Hp = i }); return (long)l.Where(e => e.Hp > 2).Sum(e => e.Hp) * 10 + l.First(e => e.Hp == 1).Hp;", 71L)]
    [InlineData("struct P { public int X; } var l = new System.Collections.Generic.List<P>(); for (int i = 0; i < 5; i++) { var p = new P(); p.X = i; l.Add(p); } l.Sort((a, b) => b.X - a.X); return (long)l[0].X * 10 + l.FindIndex(p => p.X == 1);", 43L)]
    public void Generic(string src, long expected) => Assert.Equal(expected, SlimScript.Run(src));

    [Fact]
    public void InHostGenerics()
    {
        var f = SlimScript.Compile<int, long>("n", System.IO.File.ReadAllText(System.IO.Path.Combine(System.AppContext.BaseDirectory, "Projects", "value_list.cs.txt")));
        long expect = 0; { int n = 1000; expect = n / 2; for (int i = 0; i < n; i++) expect += i * 3 + (i & 7) + i + 2; expect += n; }
        Assert.Equal(expect, f(1000));
    }
}

/// <summary>`is` / `as` with script classes through object and a base class (ScriptClassType.IsInstanceOfType).</summary>
public class ScriptTypeTestTests
{
    const string Classes = "class A { } class B : A { public int V = 7; } class C { }\n";

    [Theory]
    [InlineData("object o = new B(); o is B", true)]
    [InlineData("object o = new B(); o is A", true)]
    [InlineData("A a = new B(); a is B", true)]
    [InlineData("object o = new A(); o is B", false)]
    [InlineData("object o = new C(); o is A", false)]
    [InlineData("object o = null; o is A", false)]
    [InlineData("object o = \"s\"; o is A", false)]
    [InlineData("object o = new B(); o is not B", false)]
    [InlineData("var l = new System.Collections.Generic.List<A> { new A(), new B() }; int n = 0; foreach (var x in l) if (x is B) n++; n == 1", true)]
    public void Is(string src, bool expected) => Assert.Equal(expected, SlimScript.Run(Classes + src));

    [Theory]
    [InlineData("object o = new B(); var b = o as B; b.V", 7)]
    [InlineData("object o = new A(); var b = o as B; b == null ? 1 : 0", 1)]
    [InlineData("object o = new B(); o is B b ? b.V : -1", 7)]
    public void As(string src, int expected) => Assert.Equal(expected, SlimScript.Run(Classes + src));
}
