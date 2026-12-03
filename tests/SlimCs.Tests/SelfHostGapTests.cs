namespace SlimCs.Tests;

/// <summary>Forms SlimCs's own sources use (docs/COMPAT_SELF.md): each as small as it gets.</summary>
public class SelfHostGapTests
{
    const string U = "using System; using System.Collections.Generic; ";

    [Theory]
    [InlineData("class C { public List<int> L = null!; } string s = null; var c = new C { L = new List<int> { 4 } }; return c.L!.Count.ToString() + (s!?.Length ?? 0);", "10")]
    [InlineData("var a = new string?[3]; a[1] = \"x\"; var b = new int?[2]; b[0] = 5; return a[1] + a.Length + b[0] + (b[1] == null ? \"n\" : \"v\");", "x35n")]
    [InlineData("class C { int?[]? a = null; string[]? b = { \"q\" }; public string F() => (a == null ? \"0\" : \"1\") + b![0]; } return new C().F();", "0q")]
    [InlineData("ref struct P { public int V; public P(int v) { V = v; } public int Twice() => V * 2; } return new P(4).Twice().ToString();", "8")]
    [InlineData("Span<int> s = stackalloc int[3]; s[1] = 7; return (s[1] + s.Length).ToString();", "10")]
    [InlineData("int n = 0; try { throw new InvalidOperationException(\"a\"); } catch (Exception e) when (e.Message == \"a\") { n = 1; } try { try { throw new Exception(\"b\"); } catch (Exception e) when (e.Message == \"a\") { n = 9; } } catch (Exception) { n += 10; } return n.ToString();", "11")]
    [InlineData("class MyErr : Exception { public int Code; public MyErr(string m, int c) : base(m) { Code = c; } } string F(string s) => s ?? throw new MyErr(\"none\", 3); try { F(null); return \"no\"; } catch (MyErr e) { return e.Message + e.Code; }", "none3")]
    [InlineData("class Outer { static int W(char c) => 1; struct In { public int P; public int W() => P + 5; public int Use() => W(); } public static int R() => new In { P = 1 }.Use(); } return Outer.R().ToString();", "6")]
    [InlineData("string Hole(ReadOnlySpan<char> src) => $\"[{src.Slice(1, 2).ToString()}]\"; return Hole(\"abcd\");", "[bc]")]
    [InlineData("int x = 3; return FormattableString.Invariant($\"v={x}\");", "v=3")]
    public void Forms(string code, string expected) => Assert.Equal(expected, SlimScript.Run(U + code)!.ToString());

    // ReadOnlySpan<char> is a ReadOnlyMemory<char>: the same memory as its string / char array
    [Theory]
    [InlineData("Span<char> buf = new char[3]; ReadOnlySpan<char> t = buf; buf[0] = 'a'; buf[1] = 'b'; buf[2] = 'c'; return t.ToString() + t.Length;", "abc3")]
    [InlineData("ref struct P { readonly ReadOnlySpan<char> _s; public int Pos; public P(ReadOnlySpan<char> s) { _s = s; Pos = 0; } public char Next() => _s[Pos++]; } var p = new P(\"xyz\"); return p.Next().ToString() + p.Next();", "xy")]
    [InlineData("ReadOnlySpan<char> s = \"a_b_c\"; string r = \"\"; foreach (char c in s) if (c != '_') r += c; return r;", "abc")]
    [InlineData("ReadOnlySpan<char> s = \"12345\"; return (int.Parse(s.Slice(1, 3)) + 1).ToString();", "235")]
    [InlineData("ReadOnlySpan<char> s = \"ab*/cd\"; return s.IndexOf(\"*/\".AsSpan()).ToString() + s.Slice(4).IndexOf('d') + (s.StartsWith(\"ab\") ? \"y\" : \"n\");", "21y")]
    [InlineData("static bool Same(ReadOnlySpan<char> k, string e) { if (k.Length != e.Length) return false; for (int i = 0; i < k.Length; i++) if (k[i] != e[i]) return false; return true; } return Same(\"hello\".AsSpan(1, 3), \"ell\").ToString();", "True")]
    [InlineData("char[] a = { 'q', 'r', 's' }; ReadOnlySpan<char> s = a; a[1] = 'X'; return s.ToString();", "qXs")]
    [InlineData("bool sep = false; Span<char> buf = !sep ? default : new char[4]; return buf.Length.ToString();", "0")]
    [InlineData("ulong v = 5; return (v <= int.MaxValue ? \"i\" : \"x\") + (v <= long.MaxValue ? \"l\" : \"x\");", "il")]
    [InlineData("decimal m; ReadOnlySpan<char> t = \"1.5\"; return decimal.TryParse(t, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out m) ? m.ToString(System.Globalization.CultureInfo.InvariantCulture) : \"no\";", "1.5")]
    public void CharSpans(string code, string expected) => Assert.Equal(expected, SlimScript.Run(U + code)!.ToString());
}
