using System.Numerics;
using System.Text;
using SlimCs;

namespace SlimCs.Tests;

public enum Color { Red, Green = 5, Blue }

public class Counter
{
    public int Count;
    public string Name { get; set; } = "c";
    public void Add(int n) => Count += n;
    public static int Twice(int x) => x * 2;
}

public struct Mutable
{
    public int X;
    public bool Flag;
    public void Bump() => X++;
}

public struct Box3
{
    public Vector3 A;
    public float Tail;
    public bool B1, B2;
}

public class InteropTests
{
    [Fact]
    public void NestedStructFieldsDoNotClobberNeighbors()
    {
        var r = (Box3)SlimScript.Run("using SlimCs.Tests; using System.Numerics; var b = new Box3(); b.Tail = 9; b.B2 = true; b.A = new Vector3(1, 2, 3); b.A.Y = 5; b.B1 = true; b.A = new Vector3(); b.A.Z = 1; b")!;
        Assert.Equal(new Vector3(0, 0, 1), r.A);
        Assert.Equal(9f, r.Tail);
        Assert.True(r.B1);
        Assert.True(r.B2);
    }

    [Fact] public void StaticMethod() => Assert.Equal(3.0, SlimScript.Run("Math.Sqrt(9)"));
    [Fact] public void StaticOverload() => Assert.Equal(5, SlimScript.Run("Math.Max(2, 5)"));
    [Fact] public void StaticProperty() => Assert.Equal(int.MaxValue, SlimScript.Run("int.MaxValue"));
    [Fact] public void Const() => Assert.Equal(Math.PI, SlimScript.Run("Math.PI"));
    [Fact] public void Using() => Assert.Equal(6f, SlimScript.Run("using System.Numerics; var v = new Vector3(1, 2, 3); v.X + v.Y + v.Z"));
    [Fact] public void QualifiedType() => Assert.Equal(2f, SlimScript.Run("var v = new System.Numerics.Vector2(2, 0); v.Length()"));

    [Fact]
    public void StructOperators()
    {
        var r = SlimScript.Run("using System.Numerics; var a = new Vector3(1, 2, 3); var b = new Vector3(10, 20, 30); var c = a + b * 2; c");
        Assert.Equal(new Vector3(21, 42, 63), r);
    }

    [Fact]
    public void StructFieldPlace()
    {
        var r = SlimScript.Run("using System.Numerics; Vector3 v = new Vector3(); v.X = 1; v.Y += 2; v.Z++; v");
        Assert.Equal(new Vector3(1, 2, 1), r);
    }

    [Fact]
    public void StructStaticProperty() => Assert.Equal(Vector3.One * 3, SlimScript.Run("using System.Numerics; Vector3.One + Vector3.One + Vector3.One"));

    [Fact]
    public void StructCopySemantics() => Assert.Equal(1f, SlimScript.Run("using System.Numerics; var a = new Vector3(1, 0, 0); var b = a; b.X = 5; a.X"));

    [Fact]
    public void MutatingMethodOnLocal() => Assert.Equal(2, SlimScript.Run("using SlimCs.Tests; var m = new Mutable(); m.Bump(); m.Bump(); m.X"));

    [Fact]
    public void BoolFieldInStruct() => Assert.Equal(true, SlimScript.Run("using SlimCs.Tests; var m = new Mutable(); m.Flag = true; m.Flag"));

    [Fact]
    public void Enum()
    {
        Assert.Equal(Color.Green, SlimScript.Run("using SlimCs.Tests; Color.Green"));
        Assert.Equal(true, SlimScript.Run("using SlimCs.Tests; var c = Color.Blue; c == Color.Blue"));
        Assert.Equal(6, SlimScript.Run("using SlimCs.Tests; (int)Color.Blue"));
    }

    [Fact]
    public void ClassMembers()
    {
        var f = SlimScript.Compile<Counter, int>("c", "c.Add(3); c.Add(4); c.Count += 10; c.Name = \"x\" + c.Count; c.Count");
        var counter = new Counter();
        Assert.Equal(17, f(counter));
        Assert.Equal("x17", counter.Name);
    }

    [Fact] public void StaticOnUserClass() => Assert.Equal(8, SlimScript.Run("using SlimCs.Tests; Counter.Twice(4)"));

    [Fact]
    public void NewClass() => Assert.Equal("ab1", SlimScript.Run("using System.Text; var sb = new StringBuilder(); sb.Append(\"a\"); sb.Append(\"b\"); sb.Append(1); sb.ToString()"));

    [Fact]
    public void ReferenceEquality()
    {
        var f = SlimScript.Compile<Counter, Counter, bool>("a", "b", "a == b");
        var c = new Counter();
        Assert.True(f(c, c));
        Assert.False(f(c, new Counter()));
    }

    [Fact]
    public void StructParamAndResult()
    {
        var f = SlimScript.Compile<Vector3, float, Vector3>("v", "s", "v * s + Vector3.UnitX");
        Assert.Equal(new Vector3(3, 2, 2), f(Vector3.One, 2));
    }

    [Fact]
    public void ActionWithClass()
    {
        var a = SlimScript.CompileAction<Counter>("c", "for (int i = 0; i < 10; i++) c.Add(i);");
        var c = new Counter();
        a(c);
        Assert.Equal(45, c.Count);
    }

    [Theory]
    [InlineData("Math.Nope(1)")]
    [InlineData("var v = new System.Numerics.Vector3(1, 2); v")]
    [InlineData("Math.PI = 3")]
    [InlineData("UnknownType.Foo")]
    public void Errors(string src) => Assert.Throws<SlimCsException>(() => SlimScript.Run(src));
}

public struct DlcVec { public float A, B, C; public static DlcVec Scale(DlcVec v, float k) => v; }
public struct IntPair { public int A, B; public static IntPair Id(IntPair p, int k, bool b, string s) => p; }
public struct Mixed { public int A; public float B; public static Mixed Id(Mixed m) => m; }

public class ShapeTests
{
    [Fact]
    public void StructsShareInvokersByAbiShape()
    {
        string v3 = AotHint.For(typeof(Vector3).GetMethod("op_Multiply", new[] { typeof(Vector3), typeof(float) })!)!;
        string dlc = AotHint.For(typeof(DlcVec).GetMethod("Scale")!)!;
        Assert.Equal("SlimCs.AotHint.PSF2<SlimCs.Abi.F3, System.Single, SlimCs.Abi.F3>()", v3);
        Assert.Equal(v3, dlc);
        Assert.Equal("SlimCs.AotHint.PSF4<SlimCs.Abi.B8, System.Int64, System.Int64, System.Int64, SlimCs.Abi.B8>()", AotHint.For(typeof(IntPair).GetMethod("Id")!));
        // mixed int/float: only Win x64 classifies by size
        var mixed = AotHint.For(typeof(Mixed).GetMethod("Id")!)!;
        Assert.Contains(System.OperatingSystem.IsWindows() && System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture == System.Runtime.InteropServices.Architecture.X64 ? "SlimCs.Abi.B8" : "SlimCs.Tests.Mixed", mixed);
        Assert.Equal("SlimCs.AotHint.PVA3<System.Single, System.Single, System.Single>()", AotHint.For(typeof(Vector3).GetConstructor(new[] { typeof(float), typeof(float), typeof(float) })!));
    }
}
