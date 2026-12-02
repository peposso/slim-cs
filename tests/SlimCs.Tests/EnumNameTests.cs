namespace SlimCs.Tests
{
    /// <summary>Script enums are ints that print their member names (Expr.Enum).</summary>
    public class EnumNameTests
    {
        const string Decl = "using System; using System.Collections.Generic; using System.Linq; enum Kind { Unknown, Num, EOL = 35 } ";

        [Theory]
        [InlineData("return Kind.Num.ToString();", "Num")]
        [InlineData("Kind k = Kind.EOL; return \"\" + k;", "EOL")]
        [InlineData("Kind k = Kind.EOL; return $\"[{k}]\";", "[EOL]")]
        [InlineData("return string.Format(\"{0}\", Kind.Num);", "Num")]
        [InlineData("int r = 7; return ((Kind)r).ToString();", "7")]
        [InlineData("int r = 1; return ((Kind)r).ToString();", "Num")]
        [InlineData("class T { public Kind K = Kind.EOL; public override string ToString() => K.ToString(); } return new T().ToString();", "EOL")]
        [InlineData("string F(Kind k) => \"<\" + k + \">\"; return F(Kind.Unknown);", "<Unknown>")]
        [InlineData("string H(Kind k) => k.ToString(); return H(Kind.EOL) + H((Kind)1);", "EOLNum")]
        [InlineData("object o = Kind.Num; return o.ToString();", "Num")]
        [InlineData("Kind G(int i) { return i > 0 ? Kind.Num : Kind.EOL; } return G(1) + \",\" + G(0);", "Num,EOL")]
        [InlineData("bool b = true; return \"\" + (b ? Kind.Num : Kind.Unknown);", "Num")]
        [InlineData("class T { public static Kind Pick() => Kind.EOL; public Kind Get() { return Kind.Num; } } return T.Pick() + \",\" + new T().Get();", "EOL,Num")]
        [InlineData("Kind[] a = { Kind.Num, Kind.EOL }; string s = \"\"; foreach (var k in a) s += k; foreach (Kind k in a) s += k; return s + a[0];", "NumEOLNumEOLNum")]
        [InlineData("var a = new List<Kind> { Kind.EOL }; List<Kind> b = a; var x = b[0]; return x.ToString() + b[0];", "EOLEOL")]
        [InlineData("var k = Kind.Num; var j = k; return $\"{j}\";", "Num")]
        [InlineData("Kind k = Kind.Num; return ((int)k + 1).ToString() + (k == Kind.Num);", "2True")]
        // other generic types with an enum argument: the member's type through the host type's definition (MapTag)
        [InlineData("var d = new Dictionary<string, Kind>(); d[\"a\"] = Kind.EOL; return d[\"a\"].ToString();", "EOL")]
        [InlineData("Dictionary<string, Kind> d = new Dictionary<string, Kind> { [\"a\"] = Kind.Num }; string s = \"\"; foreach (var kv in d) s += kv.Key + \"=\" + kv.Value; return s;", "a=Num")]
        [InlineData("var d = new Dictionary<Kind, int> { [Kind.EOL] = 3 }; string s = \"\"; foreach (var k in d.Keys) s += k; foreach (var kv in d) s += $\"{kv.Key}:{kv.Value}\"; return s;", "EOLEOL:3")]
        [InlineData("var d = new Dictionary<int, Kind> { [1] = Kind.Num }; string s = \"\"; foreach (var v in d.Values) s += v; return s;", "Num")]
        [InlineData("var h = new HashSet<Kind> { Kind.Num }; string s = \"\"; foreach (var k in h) s += k; return s;", "Num")]
        [InlineData("var q = new Queue<Kind>(); q.Enqueue(Kind.EOL); return q.Peek() + \",\" + q.Dequeue();", "EOL,EOL")]
        [InlineData("var d = new Dictionary<string, List<Kind>> { [\"a\"] = new List<Kind> { Kind.Num } }; return d[\"a\"][0].ToString();", "Num")]
        [InlineData("var p = new KeyValuePair<int, Kind>(1, Kind.EOL); return p.Value.ToString();", "EOL")]
        [InlineData("class C { public Dictionary<string, Kind> M = new Dictionary<string, Kind> { [\"x\"] = Kind.Num }; } return new C().M[\"x\"].ToString();", "Num")]
        [InlineData("var d = new Dictionary<string, Kind> { [\"a\"] = Kind.EOL }; if (d.TryGetValue(\"a\", out var k)) return k.ToString(); return \"\";", "EOL")]
        [InlineData("var d = new Dictionary<string, Kind> { [\"a\"] = Kind.EOL }; Kind k; d.TryGetValue(\"a\", out k); return k.ToString();", "EOL")]
        [InlineData("var l = new List<Kind> { Kind.Num, Kind.EOL }; return l.First() + \",\" + l.Last() + \",\" + l.Where(x => x != Kind.Num).First();", "Num,EOL,EOL")]
        [InlineData("var d = new Dictionary<string, Kind> { [\"a\"] = Kind.Num }; return d.First().Value.ToString();", "Num")]
        // through the script type machinery (ScriptEnumType): lambdas, LINQ, interfaces
        [InlineData("var l = new List<Kind> { Kind.Num, Kind.EOL }; return string.Join(\",\", l.Select(x => x.ToString()));", "Num,EOL")]
        [InlineData("var l = new List<Kind> { Kind.Num, Kind.EOL }; string s = \"\"; l.ForEach(k => s += k); return s;", "NumEOL")]
        [InlineData("Kind[] a = { Kind.EOL, Kind.Num }; return Array.Find(a, x => x == Kind.Num) + \",\" + a.OrderBy(x => (int)x).First();", "Num,Num")]
        [InlineData("IEnumerable<Kind> e = new List<Kind> { Kind.EOL }; foreach (var k in e) return k.ToString(); return \"\";", "EOL")]
        [InlineData("var d = new Dictionary<Kind, string> { [Kind.Num] = \"n\" }; return d.Keys.First() + d.First().Key.ToString();", "NumNum")]
        [InlineData("Kind[][] j = { new[] { Kind.EOL } }; return j[0][0].ToString();", "EOL")]
        [InlineData("var t = Tuple.Create(Kind.EOL); return t.Item1.ToString();", "EOL")]
        public void Names(string code, string expected) => Assert.Equal(expected, SlimScript.Run(Decl + code)!.ToString());
    }
}
