using System;

namespace SlimCs.Tests
{
    /// <summary>Host static readonly fields are read at compile time and kept as constants (no boxing per read).</summary>
    [Collection("serial")]
    public class HostStaticFieldTests
    {
        [Fact]
        public void Values()
        {
            Assert.Equal("9223372036854775807|9999|00000000-0000-0000-0000-000000000000|0",
                SlimScript.Run("using System; return TimeSpan.MaxValue.Ticks + \"|\" + DateTime.MaxValue.Year + \"|\" + Guid.Empty + \"|\" + string.Empty.Length;"));
        }

        [Fact]
        public void NoAllocationPerRead()
        {
            var s = new SlimScript().Parse("using System; long s = 0; for (int i = 0; i < 10000; i++) s += TimeSpan.Zero.Ticks + DateTime.MinValue.Ticks; return s;");
            s.Run();
            long a = GC.GetAllocatedBytesForCurrentThread();
            Assert.Equal(0L, s.Run());
            Assert.True(GC.GetAllocatedBytesForCurrentThread() - a < 10000, "allocated per read");
        }
    }
}
