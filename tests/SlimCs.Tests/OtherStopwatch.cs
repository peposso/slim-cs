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
