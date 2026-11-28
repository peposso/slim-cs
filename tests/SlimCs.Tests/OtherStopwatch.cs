namespace SlimCs.Tests.Other
{
    /// <summary>Shares its simple name with System.Diagnostics.Stopwatch.</summary>
    public static class Stopwatch { public static int Tag => 42; }
}

namespace SlimCs.Tests
{
    public class Il2CppDetectTests
    {
        [Xunit.Fact]
        public void NotIl2CppOnCoreClr()
        {
            Xunit.Assert.False(SlimBindings.IsIl2Cpp);
            Xunit.Assert.False(SlimBindings.UseIl2CppMethodPointers);
        }
    }
}

namespace SlimCs.Tests
{
    public class ListOpTests
    {
        [Xunit.Fact]
        public void CountAndIndex()
        {
            var li = new System.Collections.Generic.List<int> { 3, 4, 5 };
            Xunit.Assert.Equal(12L, SlimScript.Compile<System.Collections.Generic.List<int>, long>("l", "long s = 0; for (int i = 0; i < l.Count; i++) s += l[i]; s")(li));
            var ld = new System.Collections.Generic.List<double> { 1.5, 2 };
            Xunit.Assert.Equal(3.5, SlimScript.Compile<System.Collections.Generic.List<double>, double>("l", "l[0] + l[1]")(ld));
            var ls = new System.Collections.Generic.List<string> { "a", "bc" };
            Xunit.Assert.Equal("abc2", SlimScript.Compile<System.Collections.Generic.List<string>, string>("l", "l[0] + l[1] + l.Count")(ls));
            var f = SlimScript.Compile<System.Collections.Generic.List<int>, int>("l", "l[3]");
            Xunit.Assert.ThrowsAny<System.ArgumentOutOfRangeException>(() => f(new System.Collections.Generic.List<int>(8) { 1, 2, 3 }));
            Xunit.Assert.ThrowsAny<System.Exception>(() => f(null!));
        }
    }
}

namespace SlimCs.Tests
{
    public class RecursionLiveTests
    {
        [Xunit.Fact]
        public void TempsAndRefsAcrossRecursiveCalls()
        {
            static long G(int n) => n < 3 ? n : G(n - 1) + G(n - 2) * (n + G(n - 3));
            var f = SlimScript.Compile<int, long>("k", "long G(int n) => n < 3 ? n : G(n - 1) + G(n - 2) * (n + G(n - 3)); G(k)");
            Xunit.Assert.Equal(G(14), f(14));
            var s = SlimScript.Compile<int, string>("k", "string H(int n) { string a = \"<\" + n; if (n == 0) return a; string b = H(n - 1); return a + b + H(n / 2) + \">\"; } H(k)");
            static string H(int n) { string a = "<" + n; if (n == 0) return a; string b = H(n - 1); return a + b + H(n / 2) + ">"; }
            Xunit.Assert.Equal(H(6), s(6));
        }
    }
}

namespace SlimCs.Tests
{
    public class EhAcrossCallsTests
    {
        [Fact]
        public void CatchInCallerOfThrowingCallee()
        {
            var f = SlimScript.Compile<int, string>("k", @"
string log = """";
int Boom(int n) { if (n == 0) throw new System.InvalidOperationException(""x""); return Boom(n - 1) + 1; }
int Safe(int n) { try { return Boom(n); } catch (System.InvalidOperationException) { log += ""c""; return -1; } finally { log += ""f""; } }
int Twice(int n) => Safe(n) + Safe(n);
int r = Twice(k);
r = r + Safe(k);   // the functions are callable again: busy marks / saved regions were put back
log + r");
            Assert.Equal("cfcfcf-3", f(3));
        }

        [Fact]
        public void UncaughtLeavesScript()
        {
            var f = SlimScript.Compile<int, int>("k", @"
int Deep(int n) { try { if (n == 0) throw new System.ArgumentException(""a""); return Deep(n - 1); } finally { } }
Deep(k)");
            Assert.ThrowsAny<System.Exception>(() => f(5));
            Assert.ThrowsAny<System.Exception>(() => f(2)); // runs again after an exception
        }
    }
}
