using System.Collections;
using System.Collections.Generic;
using SlimCs;

namespace SlimCs.Tests
{
    /// <summary>Duck-typed foreach: no interfaces at all.</summary>
    public class Range3
    {
        public int Disposed;
        public RangeEnum GetEnumerator() => new RangeEnum(this);
    }

    public class RangeEnum : System.IDisposable
    {
        readonly Range3 _owner; int _i = -1;
        public RangeEnum(Range3 o) => _owner = o;
        public bool MoveNext() => ++_i < 3;
        public int Current => _i * 10;
        public void Dispose() => _owner.Disposed++;
    }

    public class ForeachEnumeratorTests
    {
        const string U = "using System.Collections.Generic; using System.Linq; using SlimCs.Tests; ";

        [Theory]
        [InlineData("var r = new Range3(); int s = 0; foreach (var x in r) s += x; s + r.Disposed * 1000", 1030)]
        [InlineData("var r = new Range3(); int s = 0; foreach (var x in r) { if (x == 10) break; s += 1; } s + r.Disposed * 1000", 1001)] // Dispose after break
        [InlineData("var r = new Range3(); int s = 0; foreach (var x in r) { if (x == 10) continue; s += x; } s", 20)]
        [InlineData("var l = new List<int>(); l.Add(1); l.Add(2); l.Add(3); int s = 0; foreach (var x in l.Where(v => v != 2)) s += x; s", 4)]
        [InlineData("var l = new List<int>(); l.Add(4); int s = 0; foreach (var x in l.Select(v => v * 2)) s += x; s", 8)]
        [InlineData("var h = new HashSet<int>(); h.Add(5); h.Add(6); int s = 0; foreach (var x in h) s += x; s", 11)]       // struct enumerator -> IEnumerable<T>
        [InlineData("var d = new Dictionary<string, int>(); d[\"ab\"] = 1; d[\"c\"] = 2; int s = 0; foreach (var k in d.Keys) s += k.Length; s", 3)]
        [InlineData("var d = new Dictionary<string, int>(); d[\"a\"] = 1; d[\"b\"] = 2; int s = 0; foreach (int v in d.Values) s += v; s", 3)]
        [InlineData("int s = 0; foreach (var x in Enumerable.Range(1, 4)) s += x; s", 10)]
        public void Loops(string src, int expected) => Assert.Equal(expected, SlimScript.Run(U + src));

        [Fact]
        public void NonGenericEnumerable()
        {
            var f = SlimScript.Compile<ArrayList, int>("a", "int n = 0; foreach (string s in a) n += s.Length; n");
            Assert.Equal(3, f(new ArrayList { "ab", "c" }));
            Assert.Throws<System.InvalidCastException>(() => f(new ArrayList { "ab", 1 }));
            var g = SlimScript.Compile<ArrayList, int>("a", "int n = 0; foreach (var o in a) n++; n");
            Assert.Equal(2, g(new ArrayList { "x", 2 }));
        }

        [Fact]
        public void Errors()
        {
            Assert.Throws<SlimCsException>(() => SlimScript.Run(U + "var c = new Counter(); foreach (var x in c) { } 0"));
        }
    }
}
