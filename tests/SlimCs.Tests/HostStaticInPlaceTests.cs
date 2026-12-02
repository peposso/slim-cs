using System;
using System.Reflection;

namespace SlimCs.Tests
{
    public struct StaticPair { public int A; public float B; }

    public static class StaticHolder
    {
        public static int I = 5;
        public static long L = 1L << 40;
        public static double D = 1.5;
        public static bool B = true;
        public static short S = -3;
        public static byte U = 200;
        public static StaticPair P = new StaticPair { A = 7, B = 2.5f };
        public static string Str = "a";
        public static System.Collections.Generic.List<int>? List;
    }

    /// <summary>Host static fields read / written in place (Op.LdSt* / StSt*) through SlimBindings.StaticFieldAddress.</summary>
    [Collection("serial")]
    public unsafe class HostStaticInPlaceTests
    {
        static IntPtr Addr(FieldInfo f) => f.DeclaringType != typeof(StaticHolder) ? IntPtr.Zero : f.Name switch
        {
            "I" => (IntPtr)System.Runtime.CompilerServices.Unsafe.AsPointer(ref StaticHolder.I),
            "L" => (IntPtr)System.Runtime.CompilerServices.Unsafe.AsPointer(ref StaticHolder.L),
            "D" => (IntPtr)System.Runtime.CompilerServices.Unsafe.AsPointer(ref StaticHolder.D),
            "B" => (IntPtr)System.Runtime.CompilerServices.Unsafe.AsPointer(ref StaticHolder.B),
            "S" => (IntPtr)System.Runtime.CompilerServices.Unsafe.AsPointer(ref StaticHolder.S),
            "U" => (IntPtr)System.Runtime.CompilerServices.Unsafe.AsPointer(ref StaticHolder.U),
            "P" => (IntPtr)System.Runtime.CompilerServices.Unsafe.AsPointer(ref StaticHolder.P),
            "Str" => (IntPtr)System.Runtime.CompilerServices.Unsafe.AsPointer(ref StaticHolder.Str),
            "List" => (IntPtr)System.Runtime.CompilerServices.Unsafe.AsPointer(ref StaticHolder.List),
            _ => IntPtr.Zero,
        };

        [Fact]
        public void ReadsAndWritesInPlace()
        {
            var saved = SlimBindings.StaticFieldAddress;
            SlimBindings.StaticFieldAddress = Addr;
            try
            {
                var s = new SlimScript().Parse(@"using SlimCs.Tests;
StaticHolder.I += 1; StaticHolder.L++; StaticHolder.D *= 2; StaticHolder.B = !StaticHolder.B; StaticHolder.S -= 1; StaticHolder.U += 50;
var p = StaticHolder.P; p.A += 1; StaticHolder.P = p;
long sum = 0; for (int i = 0; i < 1000; i++) sum += StaticHolder.I;
return StaticHolder.I + ""|"" + StaticHolder.L + ""|"" + StaticHolder.D + ""|"" + StaticHolder.B + ""|"" + StaticHolder.S + ""|"" + StaticHolder.U + ""|"" + StaticHolder.P.A + "","" + StaticHolder.P.B + ""|"" + sum;");
                Assert.Equal("6|1099511627777|3|False|-4|250|8,2.5|6000", s.Run());
                Assert.Equal(6, StaticHolder.I);
                Assert.Equal(8, StaticHolder.P.A);
                long a = GC.GetAllocatedBytesForCurrentThread();
                var s2 = new SlimScript().Parse("using SlimCs.Tests; long sum = 0; for (int i = 0; i < 10000; i++) sum += StaticHolder.L + StaticHolder.P.A; return sum;");
                s2.Run();
                a = GC.GetAllocatedBytesForCurrentThread();
                s2.Run();
                Assert.True(GC.GetAllocatedBytesForCurrentThread() - a < 10000, "allocated per read");
            }
            finally { SlimBindings.StaticFieldAddress = saved; }
        }

        [Fact]
        public void ReferenceFields()
        {
            var saved = SlimBindings.StaticFieldAddress;
            SlimBindings.StaticFieldAddress = Addr;
            try
            {
                var r = SlimScript.Run(@"using SlimCs.Tests; using System.Collections.Generic;
for (int i = 0; i < 3; i++) StaticHolder.Str += i;
StaticHolder.List = new List<int> { 4, 5 }; StaticHolder.List.Add(6);
return StaticHolder.Str + ""|"" + StaticHolder.List.Count;");
                GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();
                Assert.Equal("a012|3", r);
                Assert.Equal("a012", StaticHolder.Str);
                Assert.Equal(new[] { 4, 5, 6 }, StaticHolder.List);
            }
            finally { SlimBindings.StaticFieldAddress = saved; }
        }
    }
}
