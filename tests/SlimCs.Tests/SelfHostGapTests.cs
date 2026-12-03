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

    // switch statements with patterns: case T x [when c], case T, case var x, value patterns; constants keep ==
    [Theory]
    [InlineData("class A {} class B : A { public int V = 3; } class C : A {} string F(A a) { switch (a) { case B b when b.V > 5: return \"big\"; case B b: return \"B\" + b.V; case C: return \"C\"; default: return \"?\"; } } return F(new B()) + F(new C()) + F(null);", "B3C?")]
    [InlineData("string F(object o) { switch (o) { case string s: return \"s\" + s; case int i when i > 100: return \"I\" + i; case int i: return \"i\" + (i + 1); case null: return \"null\"; default: return \"?\"; } } return F(\"x\") + F(41) + F(500) + F(null) + F(2.0);", "sxi42I500null?")]
    [InlineData("string F(int n) { switch (n) { case < 0: return \"neg\"; case 0: return \"zero\"; case > 0 and < 10: return \"small\"; default: return \"big\"; } } return F(-1) + F(0) + F(5) + F(50);", "negzerosmallbig")]
    [InlineData("string F(int n) { switch (n) { case 1: return \"one\"; case var x when x > 5: return \"big\" + x; } return \"none\"; } return F(1) + F(9) + F(3);", "onebig9none")]
    [InlineData("int s = 0; foreach (object o in new object[] { 1, \"ab\", 2 }) { switch (o) { case int i: s += i; break; case string t: s += t.Length * 10; continue; } s += 100; } return s.ToString();", "223")]
    [InlineData("int F(int a, int b) { switch (a * 8 + b) { case ((1) * 8 + (2)): return 12; case 3 * 8: return 30; default: return 0; } } return (F(1, 2) + F(3, 0)).ToString();", "42")]
    public void SwitchPatterns(string code, string expected) => Assert.Equal(expected, SlimScript.Run(U + code)!.ToString());

    // named arguments: script functions, script methods, host methods (in any order; the rest from defaults)
    [Theory]
    [InlineData("string F(int a, int b = 2, bool top = false) => a + \",\" + b + \",\" + top; return F(1, top: true) + \"|\" + F(b: 5, a: 3);", "1,2,True|3,5,False")]
    [InlineData("class C { public int K = 10; public string M(int x, bool flag = false, int y = 7) => (K + x) + \",\" + flag + \",\" + y; } var c = new C(); return c.M(1, y: 3) + \"|\" + c.M(x: 2, flag: true);", "11,False,3|12,True,7")]
    [InlineData("return string.Join(values: new[] { \"a\", \"b\" }, separator: \"-\") + \"|\" + Math.Round(2.567, digits: 1) + \"|\" + \"abc\".IndexOf(value: 'c', startIndex: 1);", "a-b|2.6|2")]
    public void NamedArguments(string code, string expected) => Assert.Equal(expected, SlimScript.Run(U + code)!.ToString());

    // property / positional / type-or patterns, `new` members, member collection initializers, typeof(G<>), collection bases (relays)
    const string PE = "class E {} class M : E { public string Name = \"\"; public E T; } class N : E { public string Name = \"\"; } ";
    [Theory]
    [InlineData(PE + "E e = new M { Name = \"Add\", T = new N { Name = \"u\" } }; return (e is M { Name: \"Add\" or \"Sub\" } m && m.T is N { Name: \"u\" }).ToString() + (e is N { Name: \"Add\" });", "TrueFalse")]
    [InlineData("var l = new List<int> { 1 }; List<int> z = null; return (l is { Count: > 0 }).ToString() + (z is { Count: > 0 }) + (z is not { });", "TrueFalseTrue")]
    [InlineData(PE + "string F(E e) => e switch { M { Name: \"a\" } m => \"Ma\" + m.Name, M { T: N } => \"MN\", { } => \"some\", _ => \"null\" }; return F(new M { Name = \"a\" }) + F(new M { T = new N() }) + F(new N()) + F(null);", "MaaMNsomenull")]
    [InlineData(PE + "string F(E e) { switch (e) { case M { Name: \"a\" } m: return \"Ma\" + m.Name; case N { Name: string q }: return \"N\" + q; default: return \"?\"; } } return F(new M { Name = \"a\" }) + F(new N { Name = \"z\" }) + F(new M());", "MaaNz?")]
    [InlineData(PE + "E e = new M { T = new N { Name = \"k\" } }; string r = \"\"; if (e is M { T: N { Name: var nm } n, Name: _ } && n.Name == \"k\") r = nm; return r;", "k")]
    [InlineData("class B { public List<string> Body = new List<string> { \"q\" }; } object o = new B(); return (o is B { Body: { Count: 1 } b } && b[0] == \"q\").ToString();", "True")]
    [InlineData("string F(string op, int n) => (op, n) switch { (\"+\", 2) => \"add\", (\"-\", _) => \"sub\", (_, > 2) => \"many\", _ => \"?\" }; return F(\"+\", 2) + F(\"-\", 1) + F(\"*\", 5) + F(\"*\", 1);", "addsubmany?")]
    [InlineData("object a = 3L, b = \"s\", c = 2.0f; return (a is int or long).ToString() + (b is int or long) + (c is double or float ? \"f\" : \"n\") + (b is not int and not long);", "TrueFalsefTrue")]
    [InlineData("enum K { A, B, C } string F(K k, string t) { switch (k) { case K.A or K.B when t == \"x\": return \"ab-x\"; case K.A or K.B: return \"ab\"; default: return \"c\"; } } return F(K.A, \"x\") + F(K.B, \"y\") + F(K.C, \"x\");", "ab-xabc")]
    [InlineData("return typeof(Nullable<>).MakeGenericType(typeof(int)).Name + typeof(Dictionary<,>).Name + typeof(System.Collections.Generic.List<>).IsGenericTypeDefinition;", "Nullable`1Dictionary`2True")]
    [InlineData("class C { public List<int> L = new List<int>(); public Dictionary<string, int> D = new Dictionary<string, int>(); public int X; } var c = new C { X = 1, L = { 2, 3 }, D = { { \"a\", 4 } } }; return c.X + \",\" + c.L.Count + c.L[1] + \",\" + c.D[\"a\"];", "1,23,4")]
    [InlineData("class Scoped : HashSet<string> { public List<string> Log = new List<string>(); public Scoped() { } public Scoped(IEnumerable<string> o) : base(o) { } public new bool Add(string n) { if (!base.Add(n)) return false; Log.Add(n); return true; } } var a = new Scoped { \"this\" }; a.Add(\"x\"); a.Add(\"x\"); var b = new Scoped(a); b.Add(\"y\"); HashSet<string> h = b; return a.Count + \",\" + a.Log.Count + \",\" + b.Count + b.Contains(\"x\") + \",\" + h.Contains(\"y\") + b.Log.Count;", "2,2,3True,True1")]
    [InlineData("class Stack2 : List<int> { public int Top => this[Count - 1]; public void Push(int v) => Add(v); } var s = new Stack2(); s.Push(3); s.Push(5); return s.Top + \",\" + s.Count;", "5,2")]
    [InlineData("class Names : List<string> { } var n = new Names(); n.Add(\"a\"); n.Add(\"b\"); return string.Join(\"-\", n) + \",\" + n.Select(x => x + \"!\").First() + \",\" + Enumerable.Count(n);", "a-b,a!,2")]
    [InlineData("class Ints : HashSet<int> { } var s = new Ints(); s.Add(4); s.Add(4); s.Add(1); return s.Sum() + \",\" + string.Join(\"+\", s.OrderBy(x => x));", "5,1+4")]
    [InlineData("object o = 3; return o is var v && v != null ? \"y\" + v : \"n\";", "y3")]
    [InlineData("object o = \"ab\"; if (o is not string s) return \"no\"; return s + s.Length;", "ab2")]
    [InlineData("object o = 3; if (o is not string s) return \"no\"; return s;", "no")]
    [InlineData("int[]? a = null; int[]? b = new[] { 4, 5 }; string[]? c = null; return (a?[1] ?? -1) + \",\" + (b?[1] ?? -1) + (c == null);", "-1,5True")]
    [InlineData("bool c = true; int[] a = c ? new[] { 1 } : new int[0]; return a.Length + \"\";", "1")]
    [InlineData("return (typeof(void) == typeof(void)) + \",\" + typeof(void).Name;", "True,Void")]
    [InlineData("delegate TR SF1<T1, TR>(T1 a); delegate void A0<T>(T x); SF1<int, string> f = x => \"v\" + x; SF1<string, int> g = s => s.Length; int n = 0; A0<int> h = x => n += x; h(5); return f(g(f(42))) + n;", "v35")]
    [InlineData("unsafe class K { static int X; static K() => X = 5; public static unsafe int Get() => X; } return K.Get() + \"\";", "5")]
    [InlineData("class A { public string Op = \"=\"; public object? C; public B? T; } class B { public string Name = \"x\"; } object s = new A { T = new B() }; if (s is not A { Op: \"=\", C: null, T: B { Name: var fn } }) return \"no\"; return fn;", "x")]
    [InlineData("class A { public string Op = \"+\"; } object s = new A(); return s is not A { Op: \"=\" } ? \"not\" : \"is\";", "not")]
    [InlineData("class H { public List<int> L = new List<int> { 1, 2 }; } var l = new List<int> { 1, 2 }; int n = 0; int F() { n++; return l.Count; } var a = new H(); return (a.L.Count is 1 or 2) + \",\" + (F() is > 5 or 2) + n + (l.Count + 1 is 3);", "True,True1True")]
    [InlineData("class K { static volatile bool B = true; public static bool Get() => B; } return K.Get() + \"\";", "True")]
    [InlineData("var a = (L: 1, X: 2); var b = (3, Y: \"y\"); var l = new List<(int A, int B)>(); l.Add((A: 1, B: 2)); Func<int, (int Sq, int Neg)> f = x => (Sq: x * x, Neg: -x); return (a.L + a.X * 10 + b.Item1 * 100 + b.Y.Length * 1000 + l[0].B * 10000) + \",\" + f(3).Sq + f(3).Neg;", "21321,9-3")]
    [InlineData("\n#if !SLIMCS\nreturn \"host\";\n#else\nreturn \"slimcs\";\n#endif", "slimcs")]
    [InlineData("unsafe class K { byte* _p; void* _f; delegate*<int, void> _g; public static int* Q(int* a, void* b) => a; public string T() { byte* x = default; void* y = default; return (x == y) + \",\" + typeof(K).Name; } } return new K().T();", "True,K")]
    [InlineData("partial class K { public int A = 1; } interface I { int Z(); } partial class K : I { public int B() => A + 1; public int Z() => 9; } I i = new K(); return new K().B() * 10 + i.Z() + \"\";", "29")]
    [InlineData("var p = new System.ComponentModel.BindingList<int>(); int n = 0; System.ComponentModel.ListChangedEventHandler h = (s, e) => n += 10; p.ListChanged += h; p.Add(1); p.ListChanged -= h; p.Add(2); return n + \"\";", "10")]
    [InlineData("class E { public virtual string N() => \"E\"; } class A : E { public override string N() => \"A\"; } class B : E { public override string N() => \"B\"; } bool f = false; var x = f ? new A() : new B(); int? m = f ? null : 5; var l = new List<(int V, int R)> { (1, 2) }; var d = f ? l[0] : default; var arr = f ? new[] { 1 } : (IList<int>)new List<int> { 1, 2 }; return x.N() + m + d.V + d.R + arr.Count;", "B5002")]
    [InlineData("class A { } class B { } string F(object o) => o switch { int i => \"i\" + (i + 1), long l when l > 5 => \"L\", A or B => \"ab\", string _ => \"s\", _ => \"?\" }; return F(1) + F(7L) + F(new B()) + F(\"x\") + F(2.0);", "i2Labs?")]
    [InlineData("int a = 1, b = 2; var s = (a, b, 3, 4, 5, 6, 7, 8, true); var (c1, c2, c3, c4, c5, c6, c7, c8, c9) = s; var t = (a, b); return s.Item8 + \",\" + s.Item9 + \",\" + c8 + \",\" + t.a + t.b;", "8,True,8,12")]
    [InlineData("int n = 0; int F() { n++; return 3; } _ = F(); int v = 4; bool D(object? o) => o == null || o is false || o is 0; return n + \",\" + (v is int k ? k : -1) + \",\" + D(null) + D(false) + D(true) + D(0) + D(1);", "1,4,TrueTrueFalseTrueFalse")]
    [InlineData("(string, int)? t = (\"a\", 1); (string, int)? u = null; string r = \"\"; if (t is (string n, int k)) r += n + k; if (u is (string n2, _)) r += n2; else r += \"-\"; return r;", "a1-")]
    [InlineData("class M { public object T; } object F(object o) { switch (o) { case M m when m.T is string s: return s + \"!\"; case M { T: int k } when k > 1: return k * 2; default: return \"?\"; } } return \"\" + F(new M { T = \"a\" }) + F(new M { T = 3 }) + F(new M { T = 1 });", "a!6?")]
    [InlineData("string F(int x) => \"v\" + x; var a = Array.ConvertAll(new[] { 1, 2 }, F); var b = Array.ConvertAll(new[] { \"3\", \"4\" }, int.Parse); var l = new List<(string Name, int Pos)> { (\"n\", 1) }; return a[1] + b[1] + l.ConvertAll(p => p.Name)[0];", "v24n")]
    [InlineData("class K { int n = 1; int E(string s) => n + s.Length; static int E(int a, int b) => a + b; static int S() => E(2, 3); public int I() => E(\"ab\") + S() + E(10, 20); } return new K().I() + \"\";", "38")]
    [InlineData("Func<int, int>? f = null; f ??= x => x * 2; int p = 0, q = 0; if (f(1) == 2) (p, q) = (3, 4); var l = new List<(string S, object? O, int N)>(); l.Add((\"a\", null, 1)); l.Add((\"b\", new List<int>(), 2)); return f(5) + \",\" + p + q + \",\" + l.Count + (l[0].O == null);", "10,34,2True")]
    public void Patterns(string code, string expected) => Assert.Equal(expected, SlimScript.Run(U + code)!.ToString());
}
