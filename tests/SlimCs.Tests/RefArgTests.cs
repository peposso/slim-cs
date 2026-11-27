using System.Numerics;
using SlimCs;

[assembly: SlimCsExport(typeof(SlimCs.Tests.RefApi))]

namespace SlimCs.Tests;

/// <summary>Exported: calls go through generated wrappers.</summary>
public static class RefApi
{
    public static void Inc(ref int x) => x++;
    public static bool Split(int v, out int hi, out int lo) { hi = v / 10; lo = v % 10; return v >= 10; }
    public static void Flip(ref bool b) => b = !b;
    public static void Next(ref char c) => c++;
    public static void Scale(ref Vector3 v, float k) => v *= k;
    public static float Sum(in Vector3 v) => v.X + v.Y + v.Z;
    public static void Name(out string s) => s = "named";
    public static void Append(ref string s) => s += "!";
    public static double Half(ref double d) { d /= 2; return d; }
    public static void Swap(ref int a, ref int b) { int t = a; a = b; b = t; }
}

/// <summary>Not exported: calls go through reflection (CallR).</summary>
public static class RefApiR
{
    public static void Inc(ref int x) => x++;
    public static bool Split(int v, out int hi, out int lo) { hi = v / 10; lo = v % 10; return v >= 10; }
    public static void Scale(ref Vector3 v, float k) => v *= k;
    public static float Sum(in Vector3 v) => v.X + v.Y + v.Z;
    public static void Append(ref string s) => s += "!";
    public static void Swap(ref int a, ref int b) { int t = a; a = b; b = t; }
}

[Collection("bindings")]
public class RefArgTests
{
    const string U = "using SlimCs.Tests; using System.Numerics; ";

    [Theory]
    [InlineData("RefApi")]
    [InlineData("RefApiR")]
    public void Ints(string api)
    {
        Assert.Equal(7, SlimScript.Run(U + $"int x = 5; {api}.Inc(ref x); {api}.Inc(ref x); x"));
        Assert.Equal(1047, SlimScript.Run(U + $"int r = 0; if ({api}.Split(47, out int hi, out var lo)) r = 1000; r + hi * 10 + lo"));
        Assert.Equal(3, SlimScript.Run(U + $"int h, l; {api}.Split(3, out h, out l); h * 10 + l"));
    }

    [Theory]
    [InlineData("RefApi")]
    [InlineData("RefApiR")]
    public void StructsAndStrings(string api)
    {
        Assert.Equal(new Vector3(2, 4, 6), SlimScript.Run(U + $"var v = new Vector3(1, 2, 3); {api}.Scale(ref v, 2); v"));
        Assert.Equal(6f, SlimScript.Run(U + $"var v = new Vector3(1, 2, 3); {api}.Sum(in v)"));
        Assert.Equal(6f, SlimScript.Run(U + $"{api}.Sum(new Vector3(1, 2, 3))")); // `in` by value
        Assert.Equal("a!!", SlimScript.Run(U + $"var s = \"a\"; {api}.Append(ref s); {api}.Append(ref s); s"));
    }

    [Theory]
    [InlineData("RefApi")]
    [InlineData("RefApiR")]
    public void ArrayElements(string api)
    {
        Assert.Equal(321, SlimScript.Run(U + $"var a = new int[] {{ 1, 2, 3 }}; {api}.Swap(ref a[0], ref a[2]); {api}.Inc(ref a[1]); {api}.Inc(ref a[1]); a[0] * 100 + (a[1] - 2) * 10 + a[2]"));
        Assert.Equal(new Vector3(2, 0, 0), SlimScript.Run(U + $"var a = new Vector3[2]; a[1] = new Vector3(1, 0, 0); {api}.Scale(ref a[1], 2); a[1]"));
        Assert.Equal("x!", SlimScript.Run(U + $"var a = new string[] {{ \"x\" }}; {api}.Append(ref a[0]); a[0]"));
        Assert.Equal(47, SlimScript.Run(U + $"var a = new int[2]; int i = 0; {api}.Split(47, out a[i], out a[i + 1]); a[0] * 10 + a[1]"));
        Assert.Throws<System.IndexOutOfRangeException>(() => SlimScript.Run(U + $"var a = new int[1]; {api}.Inc(ref a[1]); 0"));
    }

    [Fact]
    public void NarrowAndFields()
    {
        Assert.Equal(true, SlimScript.Run(U + "bool b = false; RefApi.Flip(ref b); b"));
        Assert.Equal('b', SlimScript.Run(U + "char c = 'a'; RefApi.Next(ref c); c"));
        Assert.Equal("named", SlimScript.Run(U + "RefApi.Name(out var s); s"));
        Assert.Equal(new Vector3(1, 8, 3), SlimScript.Run(U + "var v = new Vector3(1, 2, 3); int y = 0; RefApi.Inc(ref y); var w = v; w.Y = 4; RefApiR.Scale(ref w, 2); v.Y = w.Y; v"));
        Assert.Equal(2.5, SlimScript.Run(U + "double d = 10; RefApi.Half(ref d); RefApi.Half(ref d)"));
    }

    [Fact]
    public void BuiltinTryParse()
    {
        Assert.Equal(42, SlimScript.Run("int.TryParse(\"42\", out var n) ? n : -1"));
        Assert.Equal(-1, SlimScript.Run("int.TryParse(\"x\", out int n) ? n : -1"));
        var f = SlimScript.Compile<string, int>("s", "if (int.TryParse(s, out var v)) return v * 2; return 0;");
        Assert.Equal(84, f("42"));
        Assert.Equal(0, f("?"));
    }

    [Fact]
    public void UsesWrappers()
    {
        var d = new SlimScript().Parse(U + "int x = 1; RefApi.Inc(ref x); RefApi.Split(47, out int hi, out var lo); var v = new Vector3(); RefApi.Scale(ref v, 2); x").Disassemble();
        Assert.Contains("CallW", d);
        Assert.DoesNotContain("CallR", d);
    }

    [Fact]
    public void Errors()
    {
        Assert.Throws<SlimCsException>(() => SlimScript.Run(U + "RefApi.Inc(1); 0"));                 // missing ref
        Assert.Throws<SlimCsException>(() => SlimScript.Run(U + "int x = 1; RefApi.Inc(out x); 0"));  // wrong modifier
        Assert.Throws<SlimCsException>(() => SlimScript.Run(U + "long x = 1; RefApi.Inc(ref x); 0")); // exact type required
        Assert.Throws<SlimCsException>(() => SlimScript.Run(U + "RefApi.Inc(ref 3); 0"));             // not a variable
        Assert.Equal(2, SlimScript.Run(U + "int.TryParse(\"1\", out var n); int n = 2; n"));                  // redeclaring hides (CsLite)
    }
}
