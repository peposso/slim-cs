using System;

namespace SlimCs.Tests
{
    /// <summary>LINQ chains compiled as loops (Compiler.TryLinqLoop): the same results and exceptions as Enumerable.</summary>
    public class LinqLoopTests
    {
        static object? Run(string code) => SlimScript.Run("using System; using System.Linq; using System.Collections.Generic;\nint[] a = { 5, 3, 8, 1, 9, 2 }; var l = new List<int>(a); IEnumerable<int> q = l.Where(x => true);\n" + code);

        [Theory]
        [InlineData("a.Count(x => x > 2)", "4")]
        [InlineData("a.Where(x => x > 2).Count()", "4")]
        [InlineData("l.Where(x => x > 2).Select(x => x * 10).Where(x => x != 50).Count()", "3")]
        [InlineData("a.Any(x => x > 8)", "True")]
        [InlineData("a.Any(x => x > 9)", "False")]
        [InlineData("a.Where(x => x > 8).Any()", "True")]
        [InlineData("a.All(x => x > 0)", "True")]
        [InlineData("a.All(x => x > 1)", "False")]
        [InlineData("a.First(x => x > 5)", "8")]
        [InlineData("a.Select(x => x * 2).First()", "10")]
        [InlineData("a.FirstOrDefault(x => x > 50)", "0")]
        [InlineData("a.Sum(x => x * 2)", "56")]
        [InlineData("a.Where(x => (x & 1) == 1).Sum()", "18")]
        [InlineData("a.Select(x => x * 0.5).Sum()", "14")]
        [InlineData("a.Select(x => (float)x).Sum()", "28")]
        [InlineData("a.Select(x => (long)x << 40).Sum() >> 40", "28")]
        [InlineData("a.Sum(x => x * 1000000000 / 1000000000)", "2")] // (the lambda wraps as unchecked C#: only the sum is checked)
        [InlineData("a.Min(x => -x)", "-9")]
        [InlineData("a.Where(x => x < 9).Max()", "8")]
        [InlineData("a.Aggregate(100, (s, x) => s - x)", "72")]
        [InlineData("a.Aggregate(\"\", (s, x) => s + x)", "538192")]
        [InlineData("string.Join(\",\", a.Select(x => x + 1).ToArray())", "6,4,9,2,10,3")]
        [InlineData("string.Join(\",\", a.Where(x => x > 2).ToArray())", "5,3,8,9")]
        [InlineData("string.Join(\",\", l.Where(x => x > 2).Select(x => x.ToString()).ToArray())", "5,3,8,9")]
        [InlineData("string.Join(\",\", q.Where(x => x > 2).ToArray())", "5,3,8,9")]
        [InlineData("string.Join(\",\", a.Select(x => x - 1).ToList())", "4,2,7,0,8,1")]
        [InlineData("var r = l.Where(x => x > 4).ToList(); r.Add(0); r.Count", "4")]
        // the lambdas read and write the variables around them
        [InlineData("int k = 3; int n = 0; var c = a.Count(x => { return x > k; }); a.Where(x => x > k).Select(x => n += x).ToArray(); n", "22")]
        [InlineData("int k = 3; a.Where(x => x > k).Sum(x => x * k)", "66")]
        // in a loop and nested in an expression
        [InlineData("int t = 0; for (int i = 0; i < 3; i++) t += a.Count(x => x > i) * 10 + a.Where(x => x == i).Count(); t", "152")]
        public void SameAsEnumerable(string code, string expected) => Assert.Equal(expected, Run(code)!.ToString());

        [Theory]
        [InlineData("a.First(x => x > 50)", typeof(InvalidOperationException))]
        [InlineData("new int[0].Where(x => x > 0).Max()", typeof(InvalidOperationException))]
        [InlineData("new int[] { int.MaxValue, 1 }.Sum(x => x)", typeof(OverflowException))]
        public void Throws(string code, Type ex) { var e = Record.Exception(() => Run(code)); while (e != null && e.GetType() != ex && e.InnerException != null) e = e.InnerException; Assert.IsType(ex, e); }

        [Theory]
        [InlineData("a.Where(x => x > 2).Select(x => x * 2).Sum()")]
        [InlineData("a.Count(x => x > 2) + a.Aggregate(0, (s, x) => s + x)")]
        [InlineData("a.Where(x => x > 2).ToArray().Length + l.Select(x => x).ToList().Count")]
        [InlineData("int t = 0; for (int i = 0; i < 3; i++) t += a.Count(x => x > i); t")]
        public void NoDelegates(string code)
        {
            var dis = new SlimScript().Parse("using System; using System.Linq; using System.Collections.Generic; int[] a = { 5, 3, 8 }; var l = new List<int>(a); " + code).Disassemble();
            Assert.DoesNotContain("MkLambda", dis);
            Assert.DoesNotContain("MkClosure", dis);
            Assert.DoesNotContain("EnvClose", dis); // (nothing captured: CompilerClosures.ExpandedAt)
        }
    }
}
