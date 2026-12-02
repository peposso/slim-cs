namespace SlimCs.Tests
{
    /// <summary>The C# features NVorbis (ProjectTests.NVorbis_Decodes) needed, one by one.</summary>
    public class LibraryFeatureTests
    {
        static object? Run(string code) => SlimScript.Run("using System; using System.Collections.Generic; using System.Runtime.CompilerServices; using System.Threading;\n" + code);

        [Theory]
        // script interfaces: calls go by the object's class (methods, properties, indexers; extended interfaces)
        [InlineData("interface IS { int Area(); } class Sq : IS { public int A; public int Area() => A * A; } class Re : IS { public int W, H; public int Area() => W * H; } IS[] s = { new Sq { A = 3 }, new Re { W = 2, H = 5 } }; s[0].Area() * 100 + s[1].Area()", 910)]
        [InlineData("interface I { int P { get; } } class A : I { public int P => 4; } class B : I { public int P { get; set; } = 6; } I a = new A(), b = new B(); a.P * 10 + b.P", 46)]
        [InlineData("interface I { int this[int i] { get; } } class A : I { public int this[int i] => i * 2; } I a = new A(); a[21]", 42)]
        [InlineData("interface IR { int Lock(); } interface ID : IR { int X { get; } } abstract class B : IR { public virtual int Lock() => 1; } class P : B, ID { public int X => 3; public override int Lock() => 2; } class F : B { } ID d = new P(); IR f = new F(); d.Lock() * 10 + f.Lock()", 21)]
        [InlineData("interface IR : IDisposable { } class R : IR { public int N; public void Dispose() => N++; } var r = new R(); IR i = r; i.Dispose(); r.N", 1)]
        [InlineData("interface I { int P(int a, out int b); } class A : I { public int P(int a, out int b) { b = a * 2; return 1; } } I x = new A(); x.P(3, out var q) + q", 7)]
        [InlineData("class B { public virtual int P(int a, out int b) { b = 0; return 0; } } class A : B { public override int P(int a, out int b) { b = a * 2; return 1; } } B x = new A(); x.P(3, out var q) + q", 7)]
        [InlineData("interface I { int Is(object o); } class A : I { public int Is(object o) => o is I ? 1 : 0; } new A().Is(new A()) + (new A() is I ? 10 : 0)", 11)]
        // an overload beside an abstract one: only the abstract one's calls dispatch
        [InlineData("abstract class B { protected abstract int Add(int a, int b, int c); public int Add(int a, int b) => Add(a, b, 0) + 100; } class D : B { protected override int Add(int a, int b, int c) => a + b + c; } new D().Add(1, 2)", 103)]
        // explicit interface implementations (a duplicate of a member the class has is dropped)
        [InlineData("interface IP { int Bits(int n); } class P : IP { int IP.Bits(int n) => n + 1; } IP p = new P(); p.Bits(4)", 5)]
        [InlineData("namespace N.C { interface IP { int Bits(int n); } } class P : N.C.IP { int N.C.IP.Bits(int n) => n + 2; } IP p = new P(); p.Bits(4)", 6)]
        [InlineData("class R : IEnumerable<int> { public IEnumerator<int> GetEnumerator() => throw new NotSupportedException(); System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator(); public int N => 3; } new R().N", 3)]
        public void Interfaces(string code, int expected) => Assert.Equal(expected, Run(code));

        [Theory]
        // ref locals over array elements and Unsafe.Add (also across arrays), and a `ref T` parameter moved along its array
        [InlineData("var a = new float[] { 1, 2, 3, 4, 5 }; ref float d = ref Unsafe.Add(ref a[0], 1); d += 10; Unsafe.Add(ref d, 2) = 7; d = ref Unsafe.Add(ref d, 1); d *= 2; ref float e = ref a[4]; e = Unsafe.Add(ref e, -4); string.Join(\",\", a)", "1,12,6,7,1")]
        [InlineData("var a = new int[] { 1, 2, 3 }; var b = new int[] { 7, 8 }; ref int r = ref a[2]; r = ref b[1]; r += 1; a[2] * 10 + b[1]", "39")]
        [InlineData("void Two(ref int z) { z += 1; Unsafe.Add(ref z, 1) *= 10; } var a = new int[] { 1, 2, 3, 4 }; Two(ref a[0]); Two(ref Unsafe.Add(ref a[0], 2)); string.Join(\",\", a)", "2,20,4,40")]
        public void RefLocals(string code, string expected) => Assert.Equal(expected, Run(code)!.ToString());

        [Theory]
        [InlineData("var m = new Memory<byte>(new byte[] { 1, 2, 3 }, 1, 2); m.Span[1] + Memory<byte>.Empty.Length", 3)]
        [InlineData("var b = System.Buffers.ArrayPool<int>.Shared.Rent(4); b[0] = 7; int r = b[0] + System.Collections.Generic.EqualityComparer<int>.Default.GetHashCode(1); System.Buffers.ArrayPool<int>.Shared.Return(b); r", 8)]
        [InlineData("class A { public long? G { get; set; } } var a = new A(); a.G = 3; (int)(a.G ?? 0)", 3)]
        [InlineData("class C { public long? P => null; public long Q => P ?? throw new InvalidOperationException(); } int r; try { r = (int)new C().Q; } catch (InvalidOperationException) { r = -1; } r", -1)]
        [InlineData("int F(int a) => a > 0 ? a : throw new ArgumentException(); class K { public long G() => throw new NotSupportedException(); } F(2)", 2)]
        [InlineData("bool R(out long? v) { v = 5; return true; } R(out var x); (int)x.Value", 5)]
        [InlineData("bool T(int a, out int b) { b = a; return a > 1; } (T(3, out _) ? 1 : 0) + (T(0, out _) ? 10 : 0)", 1)]
        [InlineData("class Fl0 { public class Data { public int V = 1; } public int Get() => new Data().V; } class Fl1 { public class Data { public int V = 2; } public int Get() => new Data().V; } new Fl0().Get() * 10 + new Fl1().Get() + new Fl1.Data().V * 100", 212)]
        [InlineData("class C { public int V; } var j = new C[2][]; j[1] = new C[] { new C { V = 5 } }; j[1][0].V", 5)]
        [InlineData("class B { int _n = 1; public int BN() => _n; } class D : B { int _n = 2; public int DN() => _n; } var d = new D(); d.BN() * 10 + d.DN()", 12)]
        [InlineData("class C { public event Action<int> E; public void Fire(int v) => E?.Invoke(v); } int got = 0; var c = new C(); c.E += v => got = v; c.Fire(7); got", 7)]
        [InlineData("int Sum(int[] a, int o, int n) { int s = 0; for (int i = 0; i < n; i++) s += a[o + i]; return s; } int Sum(Span<int> s) => s.Length * 100; var a = new int[] { 1, 2, 3 }; Sum(a, 1, 2) + Sum(new Span<int>(a, 0, 2)) + (new Span<int>(a, 0, 0).IsEmpty ? 1000 : 0)", 1205)]
        [InlineData("bool G(ref int a, ref int b) { a++; b++; return true; } bool G() => false; class H { int x, y; public int Go() { G(ref x, ref y); return x + y; } } new H().Go()", 2)]
        [InlineData("(long, int, int) T(bool z) { if (z) return (0, 0, 0); return (5, 6, 7); } var t = T(true); var u = T(false); (int)(t.Item1 + u.Item1) + u.Item3", 12)]
        [InlineData("class C { public long N; public long R() => Volatile.Read(ref N); } var c = new C { N = 9 }; (int)c.R()", 9)]
        [InlineData("class M { public int V = 3; } class C { M _a, _b; public int Go() { var m = new M(); Interlocked.CompareExchange(ref _a, m, null); return Interlocked.CompareExchange(ref _b, m, null) == null && ReferenceEquals(_a, m) ? _a.V : 0; } } new C().Go()", 3)]
        public void Misc(string code, int expected) => Assert.Equal(expected, Run(code));

        [Theory]
        // lambdas typed by a script function's signature, by the other arm of ?:, and method groups as delegates
        [InlineData("class C { public int M() => 7; } int F(Func<C, int> a) => a(new C()); F(c => c.M())", 7)]
        [InlineData("class C { public int M() => 7; } class K { bool P(C x, Func<C, bool> f, Action<C> d) { d(x); return f(x); } public bool G() => P(new C(), c => c.M() == 7, c => c.M()); } new K().G() ? 1 : 0", 1)]
        [InlineData("Func<int, int> Pick(bool b) => b ? (Func<int, int>)(x => x + 1) : x => x * 10; Pick(true)(1) + Pick(false)(2)", 22)]
        [InlineData("class C { public int Twice(int x) => x * 2; public int Go(Func<int, int> f) => f(5); public int Run() => Go(Twice); } new C().Run()", 10)]
        [InlineData("class C { int _k = 3; int Add(int x) => x + _k; public Func<int, int> F; public void Set() { F = Add; } } var c = new C(); c.Set(); c.F(4)", 7)]
        [InlineData("class C { public int V = 4; } class K { Func<int, C> _mk; public K(Func<int, C> mk) { _mk = mk; } public K() : this(n => new C { V = n }) { } public int Go() => _mk(6).V; } new K().Go()", 6)]
        public void Lambdas(string code, int expected) => Assert.Equal(expected, Run(code));

        [Theory]
        // a script object given to the host as an interface its class lists: wrapped (ScriptAdapters)
        [InlineData("class N { public int V; } class Cmp : IComparer<N> { public int Compare(N x, N y) => x.V - y.V; } var a = new N[] { new N { V = 3 }, new N { V = 1 }, new N { V = 2 } }; Array.Sort(a, 0, 3, new Cmp()); a[0].V * 100 + a[1].V * 10 + a[2].V", 123)]
        [InlineData("class Cmp : IComparer<int> { public int Compare(int x, int y) => y - x; } var l = new List<int> { 1, 3, 2 }; l.Sort(new Cmp()); l[0]", 3)]
        [InlineData("class R : IReadOnlyList<int> { public int this[int i] => i * 10; public int Count => 3; public IEnumerator<int> GetEnumerator() => throw new NotSupportedException(); System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator(); } IReadOnlyList<int> l = null ?? new R(); int s = 0; foreach (var v in l) s += v; s + l.Count", 33)]
        [InlineData("class C { public int V = 2; public int G() => V; } var d = new Dictionary<int, C>(); d[1] = new C(); d[2] = new C { V = 5 }; int s = 0; foreach (var kv in d) s += kv.Value.G(); foreach (var v in d.Values) s += v.G() * 10; s", 77)]
        public void HostInterfaces(string code, int expected) => Assert.Equal(expected, Run(code));
    }
}
