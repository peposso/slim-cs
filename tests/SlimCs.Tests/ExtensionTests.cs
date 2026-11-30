using System.Collections.Generic;
using SlimCs;

namespace SlimCs.Tests
{
    public static class MyExt
    {
        public static int Doubled(this int x) => x * 2;
        public static string Shout(this string s, int n) => s.ToUpper() + new string('!', n);
        public static int Total(this Counter c, int extra) => c.Count + extra;
    }
}

namespace SlimCs.Tests.Other
{
    public static class HiddenExt
    {
        public static int Hidden(this int x) => x;
    }
}

namespace SlimCs.Tests
{
    public class ExtensionTests
    {
        const string U = "using System.Collections.Generic; using System.Linq; using SlimCs.Tests; ";

        [Theory]
        [InlineData("21.Doubled()", 42)]
        [InlineData("int x = 5; x.Doubled().Doubled()", 20)]
        [InlineData("\"ab\".Shout(2).Length", 4)]
        [InlineData("var c = new Counter(); c.Add(3); c.Total(4)", 7)]
        [InlineData("var l = new List<int>(); l.Add(1); l.Add(5); l.Add(7); l.Where(x => x > 2).Count()", 2)]
        [InlineData("var l = new List<int>(); l.Add(1); l.Add(2); l.Select(x => x * 10).Sum()", 30)]
        [InlineData("var l = new List<int>(); l.Add(3); l.Add(4); l.Select(x => x.ToString()).First().Length", 1)]  // TResult = string
        [InlineData("var l = new List<int>(); l.Add(3); l.Add(1); l.Add(2); var s = l.OrderBy(x => -x).ToList(); s[0] * 100 + s[1] * 10 + s[2]", 321)]
        [InlineData("var a = new int[] { 1, 2, 3, 4 }; a.Where(x => (x & 1) == 0).Select(x => x * x).Sum()", 20)]
        [InlineData("var a = new int[] { 5, 9, 2 }; a.Max() * 10 + a.Min()", 92)]
        [InlineData("var l = new List<string>(); l.Add(\"aa\"); l.Add(\"b\"); l.Any(s => s.Length == 1) ? 1 : 0", 1)]
        [InlineData("var l = new List<int>(); l.Add(2); l.Add(3); int k = 10; l.Select(x => x + k).ToList()[1]", 13)]   // capture
        [InlineData("var l = new List<int>(); l.Add(4); l.Contains(4) ? 1 : 0", 1)]                                      // instance method wins
        [InlineData("var d = new List<int>(); d.Add(1); d.Add(2); d.Add(3); d.ToDictionary(x => x, x => x * x)[3]", 9)]
        public void Calls(string src, int expected) => Assert.Equal(expected, SlimScript.Run(U + src));

        [Fact]
        public void NeedsUsing()
        {
            Assert.Throws<SlimCsException>(() => SlimScript.Run("using SlimCs.Tests; 1.Hidden()"));
            Assert.Equal(1, SlimScript.Run("using SlimCs.Tests.Other; 1.Hidden()"));
            Assert.Equal(1, SlimScript.Run("var l = new List<int> { 1, 2 }; l.Where(x => x > 1).Count()")); // System.Linq is a default namespace
            Assert.Equal(3, SlimScript.Run("var sb = new StringBuilder(); sb.Append(\"abc\"); sb.Length")); // System.Text too
        }
    }
}
