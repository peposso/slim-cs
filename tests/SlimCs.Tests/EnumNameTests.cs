namespace SlimCs.Tests
{
    /// <summary>Script enums are ints that print their member names (Expr.Enum).</summary>
    public class EnumNameTests
    {
        const string Decl = "using System.Collections.Generic; enum Kind { Unknown, Num, EOL = 35 } ";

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
        public void Names(string code, string expected) => Assert.Equal(expected, SlimScript.Run(Decl + code)!.ToString());
    }
}
