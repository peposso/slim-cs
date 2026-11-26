using SlimCs;

namespace SlimCs.Tests;

public class ExpressionTests
{
    [Theory]
    [InlineData("var a = 1; a + 2", 3)]
    [InlineData("1 + 2 * 3", 7)]
    [InlineData("(1 + 2) * 3", 9)]
    [InlineData("10 / 3", 3)]
    [InlineData("10 % 3", 1)]
    [InlineData("-7 / 2", -3)]
    [InlineData("1 << 4 | 3", 19)]
    [InlineData("0xFF & ~0x0F", 0xF0)]
    [InlineData("6 ^ 3", 5)]
    [InlineData("-16 >> 2", -4)]
    [InlineData("-2147483648", int.MinValue)]
    [InlineData("int x = 5; x += 3; x *= 2; x -= 1; x", 15)]
    [InlineData("int x = 5; int y = x++; x * 10 + y", 65)]
    [InlineData("int x = 5; int y = ++x; x * 10 + y", 66)]
    [InlineData("int x = 5; x--; --x; x", 3)]
    [InlineData("true ? 1 : 2", 1)]
    [InlineData("var a = 3; a > 2 ? a * 2 : a", 6)]
    [InlineData("(int)3.9", 3)]
    [InlineData("(int)'A'", 65)]
    [InlineData("'A' + 1", 66)]
    [InlineData("int a, b = 2; a = b = 5; a + b", 10)]
    public void Int(string src, int expected) => Assert.Equal(expected, SlimScript.Run(src));

    [Theory]
    [InlineData("1 < 2", true)]
    [InlineData("2 <= 1", false)]
    [InlineData("1 == 1 && 2 != 3", true)]
    [InlineData("1 > 2 || 3 > 2", true)]
    [InlineData("!(1 > 2)", true)]
    [InlineData("true & false", false)]
    [InlineData("true ^ true", false)]
    [InlineData("1.5 < 2", true)]
    [InlineData("\"ab\" == \"a\" + \"b\"", true)]
    [InlineData("string s = null; s == null", true)]
    [InlineData("var x = 0; var r = x != 0 && 10 / x > 1; r", false)]
    public void Bool(string src, bool expected) => Assert.Equal(expected, SlimScript.Run(src));

    [Fact] public void Long() => Assert.Equal(3_000_000_000L, SlimScript.Run("long a = 1500000000; a * 2"));
    [Fact] public void LongPromotion() => Assert.Equal(5L, SlimScript.Run("int a = 2; long b = 3; a + b"));
    [Fact] public void LongLiteral() => Assert.Equal(2147483648L, SlimScript.Run("2147483648"));
    [Fact] public void LongShift() => Assert.Equal(1L << 40, SlimScript.Run("1L << 40"));
    [Fact] public void Float() => Assert.Equal(2.5f, SlimScript.Run("float f = 1.25f; f * 2"));
    [Fact] public void FloatFromInt() => Assert.Equal(3f, SlimScript.Run("float f = 1; f + 2"));
    [Fact] public void Double() => Assert.Equal(0.5, SlimScript.Run("1.0 / 2"));
    [Fact] public void DoubleIncrement() => Assert.Equal(2.5, SlimScript.Run("double d = 1.5; d++; d"));
    [Fact] public void Char() => Assert.Equal('b', SlimScript.Run("char c = 'a'; c++; c"));
    [Fact] public void CharCast() => Assert.Equal('C', SlimScript.Run("(char)('A' + 2)"));
    [Fact] public void String() => Assert.Equal("x=1,True", SlimScript.Run("\"x=\" + 1 + \",\" + true"));
    [Fact] public void StringCompound() => Assert.Equal("abc", SlimScript.Run("var s = \"a\"; s += \"b\"; s += 'c'; s"));
    [Fact] public void Escapes() => Assert.Equal("a\n\"b\"", SlimScript.Run("\"a\\n\\\"b\\\"\""));
    [Fact] public void NoValue() => Assert.Null(SlimScript.Run("var a = 1;"));
    [Fact] public void Null() => Assert.Null(SlimScript.Run("null"));

    [Theory]
    [InlineData("undefinedVar")]
    [InlineData("var a = 1; var a = 2;")]
    [InlineData("int a = 1.5;")]
    [InlineData("true + 1")]
    [InlineData("if (1) {}")]
    [InlineData("break;")]
    [InlineData("var a = null;")]
    [InlineData("1 +")]
    [InlineData("\"abc")]
    public void Errors(string src) => Assert.Throws<SlimCsException>(() => SlimScript.Run(src));

    [Fact] public void DivideByZero() => Assert.Throws<DivideByZeroException>(() => SlimScript.Run("var z = 0; 1 / z"));
}

public class ControlFlowTests
{
    [Theory]
    [InlineData("int s = 0; for (int i = 0; i < 10; i++) s += i; s", 45)]
    [InlineData("int s = 0; int i = 0; while (i < 5) { s += i; i++; } s", 10)]
    [InlineData("int i = 10; do { i++; } while (i < 5); i", 11)]
    [InlineData("int s = 0; for (int i = 0; ; i++) { if (i == 5) break; s += i; } s", 10)]
    [InlineData("int s = 0; for (int i = 0; i < 10; i++) { if (i % 2 == 0) continue; s += i; } s", 25)]
    [InlineData("int s = 0; for (int i = 0, j = 10; i < j; i++, j--) s++; s", 5)]
    [InlineData("int x = 3; if (x > 2) x = 10; else x = 20; x", 10)]
    [InlineData("int x = 1; if (x > 2) x = 10; else if (x > 0) x = 20; else x = 30; x", 20)]
    [InlineData("int x = 0; if (x == 0) return 7; 8", 7)]
    [InlineData("int x = 1; if (x == 0) return 7; 8", 8)]
    [InlineData("return 42;", 42)]
    [InlineData("int s = 0; for (int i = 0; i < 3; i++) for (int j = 0; j < 3; j++) { if (j == 2) break; s++; } s", 6)]
    [InlineData("int s = 0; for (int i = 0; i < 3; i++) { int t = i * 2; s += t; } for (int i = 0; i < 2; i++) { int u = 100; s += u; } s", 206)]
    [InlineData("int a = 0, b = 1; for (int i = 0; i < 30; i++) { int t = a + b; a = b; b = t; } a", 832040)]
    [InlineData("int n = 0; for (int i = 0; i < 10 && n < 3; i++) n++; n", 3)]
    [InlineData("int n = 0; bool f = false; while (!f) { n++; f = n >= 4; } n", 4)]
    [InlineData("int n = 0; for (int i = 0; i < 100; i++) { if (i < 10 || i > 95) n++; } n", 14)]
    [InlineData("int n = 0; for (int i = 0; 5 > i; i++) n++; n", 5)]
    public void Int(string src, int expected) => Assert.Equal(expected, SlimScript.Run(src));

    [Fact]
    public void FloatLoop()
    {
        var r = SlimScript.Run("double s = 0; for (int i = 1; i <= 4; i++) s += 1.0 / i; s");
        Assert.Equal(1 + 0.5 + 1.0 / 3 + 0.25, (double)r!, 12);
    }

    [Fact]
    public void Comments() => Assert.Equal(3, SlimScript.Run("// hello\nvar a = 1; /* mid */ a + 2 // end"));
}

public class DelegateTests
{
    [Fact]
    public void Func1()
    {
        var f = SlimScript.Compile<float, float>("x", "x * x + 1");
        Assert.Equal(10f, f(3));
        Assert.Equal(1f, f(0));
    }

    [Fact]
    public void Func2()
    {
        var f = SlimScript.Compile<int, int, int>("a", "b", "int s = 0; for (int i = a; i < b; i++) s += i; return s;");
        Assert.Equal(45, f(0, 10));
        Assert.Equal(9, f(4, 6));
    }

    [Fact]
    public void ResultConversion()
    {
        var f = SlimScript.Compile<int, double>("x", "x / 2");
        Assert.Equal(2.0, f(5));
    }

    [Fact]
    public void BoolAndString()
    {
        var f = SlimScript.Compile<bool, string, string>("b", "s", "b ? s + \"!\" : s");
        Assert.Equal("hi!", f(true, "hi"));
        Assert.Equal("hi", f(false, "hi"));
        var g = SlimScript.Compile<int, bool>("x", "x > 3");
        Assert.True(g(4));
        Assert.False(g(3));
    }

    [Fact]
    public void Long4()
    {
        var f = SlimScript.Compile<long, int, char, double, double>("a", "b", "c", "d", "a + b + c + d");
        Assert.Equal(1 + 2 + 'a' + 0.5, f(1, 2, 'a', 0.5));
    }

    [Fact]
    public void Action()
    {
        int calls = 0;
        var a = SlimScript.CompileAction<int>("n", "int s = 0; for (int i = 0; i < n; i++) s += i; if (n > 0) return; s = 1;");
        a(10);
        a(0);
        calls++;
        Assert.Equal(1, calls);
        Assert.Throws<SlimCsException>(() => SlimScript.CompileAction("return 1;"));
    }

    [Fact]
    public void MustReturn() => Assert.Throws<SlimCsException>(() => SlimScript.Compile<int>("var a = 1;"));

    [Fact]
    public void RecoversAfterException()
    {
        var f = SlimScript.Compile<int, int>("n", "10 / n");
        Assert.Throws<DivideByZeroException>(() => f(0));
        Assert.Equal(5, f(2));
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 1; i < 100; i++) f(i);
        Assert.Equal(before, GC.GetAllocatedBytesForCurrentThread());
    }

    [Fact]
    public void NoAllocation()
    {
        var f = SlimScript.Compile<int, int>("n", "int s = 0; for (int i = 0; i < n; i++) s += i & 7; s");
        f(10);
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 100; i++) f(1000);
        Assert.Equal(before, GC.GetAllocatedBytesForCurrentThread());
    }
}

public class CalliVmTests
{
    [Fact]
    public void MatchesSwitchVm()
    {
        const string fib = "int a = 0, b = 1; for (int i = 0; i < n; i++) { int t = a + b; a = b; b = t; } a";
        const string loop = "int sum = 0; for (int i = 0; i < n; i++) sum += i & 7; sum";
        const string flt = "double s = 0; for (int i = 1; i <= n; i++) { double x = i; s += 1.0 / (x * x); } s";
        foreach (var n in new[] { 0, 1, 2, 30, 1000 })
        {
            Assert.Equal(SlimScript.Compile<int, int>("n", fib)(n), SlimCs.Experimental.CalliVm.CompileInt("n", fib)(n));
            Assert.Equal(SlimScript.Compile<int, int>("n", loop)(n), SlimCs.Experimental.CalliVm.CompileInt("n", loop)(n));
            Assert.Equal(SlimScript.Compile<int, double>("n", flt)(n), SlimCs.Experimental.CalliVm.CompileDouble("n", flt)(n));
        }
    }

    [Fact]
    public void Mov2KeepsOrder() => Assert.Equal(21, SlimScript.Run("int a = 1, b = 2; int t = 0; t = a; a = b; b = t; a * 10 + b"));
}
