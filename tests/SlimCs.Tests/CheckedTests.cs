using System;

namespace SlimCs.Tests
{
    /// <summary>`checked` / `unchecked`: overflow throws OverflowException inside checked, wraps elsewhere (as C#).</summary>
    public class CheckedTests
    {
        static object? Run(string code) => SlimScript.Run("using System;\n" + code);

        [Theory]
        [InlineData("int a = int.MaxValue; checked(a + 1)")]
        [InlineData("int a = int.MinValue; checked(a - 1)")]
        [InlineData("int a = 1 << 20; checked(a * a)")]
        [InlineData("long a = long.MaxValue; checked(a + 1)")]
        [InlineData("uint a = 0; checked(a - 1)")]
        [InlineData("ulong a = ulong.MaxValue; checked(a * 2)")]
        [InlineData("int a = int.MinValue; checked(-a)")]
        [InlineData("long a = 1L << 40; checked((int)a)")]
        [InlineData("int a = -1; checked((uint)a)")]
        [InlineData("int a = 300; checked((byte)a)")]
        [InlineData("double d = 1e10; checked((int)d)")]
        [InlineData("double d = double.NaN; checked((long)d)")]
        [InlineData("ulong u = ulong.MaxValue; checked((long)u)")]
        [InlineData("int a = int.MaxValue; checked { a++; } a")]
        [InlineData("int a = int.MaxValue; checked { a += 1; } a")]
        [InlineData("int[] x = { int.MaxValue }; checked { x[0]++; } x[0]")]
        [InlineData("int[] x = { int.MaxValue }; checked { x[0] += 1; } x[0]")]
        [InlineData("int a = int.MaxValue; int F(int v) => v; checked { return F(a + 1); }")]
        [InlineData("int a = int.MaxValue; Func<int> f = () => checked(a + 1); f()")]
        // byte / short / char: the compound assignment's narrowing, and ++ / --
        [InlineData("byte b = 250; checked { b += 10; } b")]
        [InlineData("short h = short.MinValue; checked { h -= 1; } h")]
        [InlineData("sbyte c = 127; checked { c++; } c")]
        [InlineData("byte b = 0; checked { b--; } b")]
        [InlineData("char ch = (char)65535; checked { ch++; } ch")]
        [InlineData("byte[] x = { 200 }; checked { x[0] += 100; } x[0]")]
        [InlineData("class C { public short F = 32000; } var o = new C(); checked { o.F += 1000; } o.F")]
        [InlineData("ushort u = 2; checked { u *= 65535; } u")]
        public void Throws(string code) => Assert.IsType<OverflowException>(Inner(Record.Exception(() => Run(code))));

        [Theory]
        [InlineData("int a = int.MaxValue; a + 1", "-2147483648")]
        [InlineData("int a = int.MaxValue; unchecked(a + 1)", "-2147483648")]
        [InlineData("int a = int.MaxValue; checked { return unchecked(a + 1); }", "-2147483648")]
        [InlineData("int a = int.MaxValue; checked { unchecked { a++; } } a", "-2147483648")]
        [InlineData("long a = 1L << 40; (int)a", "0")]
        [InlineData("int a = 3000000; checked(a * 1000 / 1000)", "")]
        [InlineData("int a = 20; long b = 3; checked(a * 3 + (int)b - 1)", "62")]
        [InlineData("double d = 3.9; checked((int)d)", "3")]
        [InlineData("double d = -3.9; checked((int)d)", "-3")]
        [InlineData("int a = 200; checked((byte)a)", "200")]
        [InlineData("int a = 65; checked((char)a)", "A")]
        [InlineData("uint u = 5; checked(u - 2)", "3")]
        [InlineData("int a = int.MaxValue; int F(int v) => v + 1; checked(F(a))", "-2147483648")] // a function's own body is not checked
        [InlineData("int a = int.MaxValue; try { return checked(a + 1); } catch (OverflowException) { return -1; }", "-1")]
        [InlineData("byte b = 250; checked { b += 5; } b", "255")]
        [InlineData("byte b = 250; b += 10; b", "4")]
        [InlineData("short h = -32767; checked { h--; } h", "-32768")]
        [InlineData("byte[] x = { 200 }; checked { x[0] += 55; } x[0]", "255")]
        [InlineData("class C { public short F = 32000; } var o = new C(); checked { o.F += 767; } o.F", "32767")]
        public void Values(string code, string expected)
        {
            if (expected == "") { Assert.IsType<OverflowException>(Inner(Record.Exception(() => Run(code)))); return; }
            Assert.Equal(expected, Run(code)!.ToString());
        }

        static Exception? Inner(Exception? e)
        {
            while (e != null && !(e is OverflowException) && e.InnerException != null) e = e.InnerException;
            return e;
        }
    }
}
