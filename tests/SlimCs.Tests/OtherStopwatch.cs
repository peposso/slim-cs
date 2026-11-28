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
