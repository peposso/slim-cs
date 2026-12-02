using System;
using System.Collections.Generic;

[assembly: SlimCs.SlimCsRelay(typeof(SlimCs.Tests.Animal))]
[assembly: SlimCs.SlimCsRelay(typeof(SlimCs.Tests.Grid))]
[assembly: SlimCs.SlimCsRelay(typeof(SlimCs.Tests.IRow))]
[assembly: SlimCs.SlimCsRelay(typeof(SlimCs.Tests.RefWorker))]
[assembly: SlimCs.SlimCsRelay(typeof(SlimCs.Tests.Stepper))]
[assembly: SlimCs.SlimCsRelay(typeof(SlimCs.Tests.IArea))]
[assembly: SlimCs.SlimCsRelay(typeof(SlimCs.Tests.IPair<>))]
[assembly: SlimCs.SlimCsRelay(typeof(SlimCs.Tests.IMap2<,>))]
[assembly: SlimCs.SlimCsRelay(typeof(SlimCs.Tests.Cell<>))]
[assembly: SlimCs.SlimCsRelay(typeof(SlimCs.Tests.Cell<bool>))]
[assembly: SlimCs.SlimCsRelay(typeof(SlimCs.Tests.IRated<>))]
[assembly: SlimCs.SlimCsRelay(typeof(SlimCs.Tests.Registry<>))]
[assembly: SlimCs.SlimCsRelay(typeof(SlimCs.Tests.ReadmeEnemy))]

namespace SlimCs.Tests
{
    // host types the generator writes relays for (SlimCs.Generated.Relay_*)

    public abstract class Animal
    {
        public string Name;
        public int Hits;
        protected Animal(string name) { Name = name; }
        protected Animal() : this("?") { }
        public abstract string Sound();
        public virtual int Legs => 4;
        public virtual string Label { get; set; } = "animal";
        protected virtual void OnHit(int power) => Hits += power;
        public void Hit(int power) => OnHit(power);
        public string Say() => Name + ":" + Sound() + ":" + Legs;
        public static string SayAll(IEnumerable<Animal> l) { var s = ""; foreach (var a in l) s += a.Say() + " "; return s.Trim(); }
    }

    public class Stepper
    {
        public int Total;
        public virtual int Step() => 1;
        public virtual int Step(int k) => k; // an overload: found by its delegate type
        public int Run(int n) { for (int i = 0; i < n; i++) Total += Step() + Step(i); return Total; }
    }

    // README's example
    public abstract class ReadmeEnemy { public int Hp = 10; public abstract int Damage(int x); public void Hit(int x) => Hp -= Damage(x); }

    public interface IArea { double Area(); string Name { get; } }
    public static class AreaHost { public static string Show(IArea a) => a.Name + "=" + a.Area(); }

    // an open generic interface: the relay is Relay_IPair<T>, closed when a script lists a construction of it
    public interface IPair<in T> { bool Same(T a, T b); string Tag { get; } }

    // an open generic class: a constructor taking the type parameter, virtual members
    public abstract class Cell<T>
    {
        public T Value;
        protected Cell(T value) { Value = value; }
        public virtual T Get() => Value;
        public virtual string Show() => "cell:" + Value;
    }

    public static class GenericHost
    {
        public static bool Both(IPair<int> p, int a, int b) => p.Same(a, b);
        public static bool BothObj(IPair<ScriptObject> p, ScriptObject a, ScriptObject b) => p.Same(a, b);
        public static string ShowInt(Cell<int> c) => c.Show() + "=" + c.Get();
        public static string ShowBool(Cell<bool> c) => c.Show() + "=" + c.Get();
        public static string ShowNull(Cell<int?> c) => (c.Get() ?? -1).ToString();
        public static int RateOf(IRated<string> r, string s) => r.Rate(s);
        public static int RegCount(Registry<List<int>> r) => r.Count + r.Create().Count;
    }

    // an open generic base with constraints: the generated relay class copies them
    public interface IRated<in T> where T : class { int Rate(T x); }

    public abstract class Registry<T> where T : class, new()
    {
        public T Item = new T();
        protected Registry() { }
        public abstract T Create();
        public virtual int Count => 1;
    }

    // two type parameters: registered as typeof(Relay_IMap2<,>)
    public interface IMap2<TK, TV> { TV Get(TK k); }
    public static class Map2Host { public static string Ask(IMap2<string, int> m) => "a=" + m.Get("a"); }

    // ref / out / in parameters: the relay passes SlimCs.Ref<T> cells (the script's form of them) and copies them back
    public abstract class RefWorker
    {
        public abstract bool TryParse(string s, out int v);
        public virtual void Bump(ref int x) => x += 1;
        public virtual int Sum(in int a, int b) => a + b;
        public string Run(string s) { int n = 5; Bump(ref n); return TryParse(s, out var v) ? (v + n + Sum(1, 2)).ToString() : "no"; }
        public void BumpVia(ref int x) => Bump(ref x); // (the script's Bump calling it: Bump runs again inside itself)
        public int BumpMany(int n) { int x = 0; for (int i = 0; i < n; i++) Bump(ref x); return x; }
    }

    // indexers (the script's get_Item / set_Item), and a generic abstract method (not relayed: SLIMCS001, it throws)
    public abstract class Grid
    {
        public abstract int this[int x, int y] { get; set; }
        public virtual string this[string k] => "base:" + k;
        public abstract T Pick<T>(T a);
        public int Diagonal(int n) { int s = 0; for (int i = 0; i < n; i++) { this[i, i] = i + 1; s += this[i, i]; } return s; }
        public string Named(string k) => this[k];
    }

    public interface IRow { int this[int i] { get; } int Count { get; } }
    public static class RowHost { public static int Sum(IRow r) { int s = 0; for (int i = 0; i < r.Count; i++) s += r[i]; return s; } }

    public class GeneratedRelayTests
    {
        static object? Run(string code)
        {
            var e = new SlimScript();
            e.Namespaces.Add("SlimCs.Tests");
            return e.Parse(code).Run();
        }

        [Theory]
        // an abstract class: constructor arguments, an abstract method, a virtual property, a protected virtual method
        [InlineData("class Dog : Animal { public Dog() : base(\"dog\") { } public override string Sound() => \"woof\"; } new Dog().Say()", "dog:woof:4")]
        [InlineData("class Goblin : ReadmeEnemy { public override int Damage(int x) => x * 3; } var g = new Goblin(); g.Hit(2); g.Hp", 4)]
        [InlineData("class Bird : Animal { public Bird() : base(\"bird\") { } public override string Sound() => \"tweet\"; public override int Legs => 2; } var l = new List<Animal> { new Bird() }; Animal.SayAll(l)", "bird:tweet:2")]
        [InlineData("class Cat : Animal { public override string Sound() => Name; protected override void OnHit(int p) { base.OnHit(p * 10); } } var c = new Cat(); c.Hit(2); c.Hits + \":\" + c.Say()", "20:?:?:4")]
        [InlineData("class Cat : Animal { public override string Sound() => \"m\"; } var c = new Cat(); c.Label = \"x\"; Animal a = c; a.Label", "x")]
        // a plain class: overloads of a virtual method, the base's code calling back the script's overrides
        [InlineData("class Fast : Stepper { public override int Step() => 10; } new Fast().Run(3)", 33)]
        [InlineData("class Both : Stepper { public override int Step() => 10; public override int Step(int k) => k * 100; } new Both().Run(3)", 330)]
        [InlineData("class Same : Stepper { } new Same().Run(3)", 6)]
        // an interface: methods and a property
        [InlineData("class Sq : IArea { public double S = 3; public double Area() => S * S; public string Name => \"sq\"; } AreaHost.Show(new Sq())", "sq=9")]
        // an open generic interface and class: the relay closed over the construction the script names
        [InlineData("class Odd : IPair<int> { public string Tag => \"o\"; public bool Same(int a, int b) => (a + b) % 2 == 1; } GenericHost.Both(new Odd(), 2, 3)", true)]
        [InlineData("class Eq : IPair<int> { public string Tag => \"e\"; public bool Same(int a, int b) => a == b; } GenericHost.Both(new Eq(), 2, 3)", false)]
        [InlineData("class Twice : Cell<int> { public Twice() : base(7) { } public override int Get() => Value * 2; } GenericHost.ShowInt(new Twice())", "cell:7=14")]
        // a construction named in the attribute: its own plain relay (no closing at run time; what AOT wants)
        [InlineData("class Flag : Cell<bool> { public Flag() : base(true) { } public override bool Get() => !Value; } GenericHost.ShowBool(new Flag())", "cell:True=False")]
        // a script class as the type argument (erased: the relay is closed over ScriptObject)
        [InlineData("class P { public int V; public P(int v) { V = v; } } class PSame : IPair<P> { public string Tag => \"p\"; public bool Same(P a, P b) => a.V == b.V; } GenericHost.BothObj(new PSame(), new P(1), new P(1))", true)]
        // the base's constraints (where T : class / class, new()) go on the relay class too
        [InlineData("class Len : IRated<string> { public int Rate(string s) => s.Length; } GenericHost.RateOf(new Len(), \"abcd\")", 4)]
        [InlineData("class Reg : Registry<List<int>> { public override List<int> Create() => new List<int> { 1, 2 }; } GenericHost.RegCount(new Reg())", 3)]
        // a nullable value type as the type argument: the constructor's argument is a boxed int
        [InlineData("class NC : Cell<int?> { public NC() : base(5) { } public override int? Get() => Value + 1; } GenericHost.ShowNull(new NC())", "6")]
        public void Generated(string code, object expected) => Assert.Equal(expected, Run(code));

        [Theory]
        [InlineData("class P : RefWorker { public override bool TryParse(string s, out int v) { v = s.Length; return v > 0; } public override void Bump(ref int x) { x *= 10; } } new P().Run(\"abc\")", "56")]
        [InlineData("class P : RefWorker { public override bool TryParse(string s, out int v) { v = s.Length; return v > 0; } } new P().Run(\"abc\")", "12")]
        [InlineData("class P : RefWorker { public override bool TryParse(string s, out int v) { v = 0; return false; } } new P().Run(\"\")", "no")]
        [InlineData("class P : RefWorker { public override bool TryParse(string s, out int v) { v = s.Length; return true; } public override void Bump(ref int x) { base.Bump(ref x); x *= 2; } public override int Sum(in int a, int b) => a * b; } new P().Run(\"ab\")", "16")]
        public void RefOutIn(string code, string expected) => Assert.Equal(expected, Run(code));

        [Theory]
        [InlineData("class G : Grid { int[] d = new int[100]; public override int this[int x, int y] { get => d[x * 10 + y]; set => d[x * 10 + y] = value * 2; } } new G().Diagonal(3)", "12")]
        [InlineData("class G : Grid { public override int this[int x, int y] { get => 0; set { } } public override string this[string k] => \"s:\" + k; } new G().Named(\"a\")", "s:a")]
        [InlineData("class G : Grid { public override int this[int x, int y] { get => 0; set { } } } new G().Named(\"a\")", "base:a")]
        [InlineData("class R : IRow { public int this[int i] => i * 10; public int Count => 4; } RowHost.Sum(new R())", "60")]
        public void Indexers(string code, string expected) => Assert.Equal(expected, Run(code)!.ToString());

        [Fact]
        public void AGenericAbstractMethodThrows()
        {
            var ex = Assert.ThrowsAny<Exception>(() => Run("class G : Grid { public override int this[int x, int y] { get => 0; set { } } } Grid g = new G(); g.Pick(1)"));
            Assert.Contains("中継できません", ex.ToString());
        }

        [Fact]
        public void RefCellsInANestedCall()
        {
            // the outer call's cell stays its own while the inner one runs (it takes a new one)
            Assert.Equal(3, Run("class P : RefWorker { public override bool TryParse(string s, out int v) { v = 0; return false; } public override void Bump(ref int x) { x += 1; if (x < 3) BumpVia(ref x); } } new P().BumpMany(1)"));
        }

        [Fact]
        public void RefCellsAreReused()
        {
            var e = new SlimScript();
            e.Namespaces.Add("SlimCs.Tests");
            var w = (RefWorker)e.Parse("class P : RefWorker { public override bool TryParse(string s, out int v) { v = 0; return false; } public override void Bump(ref int x) { x += 2; } } (RefWorker)new P()").Run()!;
            Assert.Equal(20, w.BumpMany(10)); // warm (the delegate found, the cell made)
            long before = GC.GetAllocatedBytesForCurrentThread();
            int r = w.BumpMany(10000);
            long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
            Assert.Equal(20000, r);
            // a new cell per call would be 24 bytes each (240000); a one-off runtime allocation during the loop (seen: 7608
            // bytes, 1 run in 40 of tools/test_loop.sh) is not one
            Assert.True(bytes < 24 * 10000 / 10, bytes + " bytes");
        }

        [Fact]
        public void TwoTypeParameters() => Assert.Equal("a=1", Run("class M : IMap2<string, int> { public int Get(string k) => k.Length; } Map2Host.Ask(new M())"));

        [Fact]
        public void AMissingAbstractMemberThrows()
        {
            var ex = Assert.ThrowsAny<Exception>(() => Run("class Mute : Animal { } new Mute().Say()"));
            Assert.Contains("Sound", ex.ToString());
        }
    }
}
