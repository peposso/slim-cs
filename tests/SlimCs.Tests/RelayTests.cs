using System;
using System.Collections.Generic;

namespace SlimCs.Tests
{
    // ---- host types scripts derive from ----

    public abstract class Shape
    {
        public string Tag = "shape";
        public abstract double Area();
        public virtual string Describe() => Tag + ":" + Area();
        public static double Total(IEnumerable<Shape> shapes) { double s = 0; foreach (var x in shapes) s += x.Area(); return s; }
    }

    public class Enemy
    {
        public int Hp;
        public Enemy(int hp) { Hp = hp; }
        public virtual int Damage(int x) => x;
        public void Hit(int x) => Hp -= Damage(x);
        public int Twice() => Damage(1) * 2;
    }

    public interface IScorer { int Score(int x); }
    public static class Host
    {
        public static int Use(IScorer s, int x) => s.Score(x) + 1;
        public static Enemy Pass(Enemy e) => e;
    }

    // ---- their relays (written ahead: what a generator would make) ----

    public sealed class ShapeRelay : Shape, IScriptRelay
    {
        public ScriptObject Script { get; }
        Func<ScriptObject, double>? _area; Func<ScriptObject, string>? _describe; bool _found;
        public ShapeRelay(ScriptObject o) { Script = o; }
        void Find()
        {
            if (_found) return;
            _area = ScriptRelays.Find<Func<ScriptObject, double>>(Script, "Area");
            _describe = ScriptRelays.Find<Func<ScriptObject, string>>(Script, "Describe");
            _found = true;
        }
        public override double Area() { Find(); return _area != null ? _area(Script) : throw new NotImplementedException("Area"); }
        public override string Describe() { Find(); return _describe != null ? _describe(Script) : base.Describe(); }
        public string BaseDescribe() => base.Describe();
    }

    public sealed class EnemyRelay : Enemy, IScriptRelay
    {
        public ScriptObject Script { get; }
        readonly Func<ScriptObject, int, int>? _damage;
        public EnemyRelay(ScriptObject o, int hp) : base(hp) { Script = o; _damage = ScriptRelays.Find<Func<ScriptObject, int, int>>(o, "Damage"); }
        public override int Damage(int x) => _damage != null ? _damage(Script, x) : base.Damage(x);
        public int BaseDamage(int x) => base.Damage(x);
    }

    public sealed class ScorerRelay : IScorer, IScriptRelay
    {
        public ScriptObject Script { get; }
        readonly Func<ScriptObject, int, int> _score;
        public ScorerRelay(ScriptObject o) { Script = o; _score = ScriptRelays.Find<Func<ScriptObject, int, int>>(o, "Score")!; }
        public int Score(int x) => _score(Script, x);
    }

    public class RelayTests
    {
        static object? Run(string code)
        {
            var e = new SlimScript();
            e.Namespaces.Add("SlimCs.Tests");
            e.AddRelay<Shape, ShapeRelay>(o => new ShapeRelay(o));
            e.AddRelay<Enemy, EnemyRelay>((o, a) => new EnemyRelay(o, (int)a[0]!));
            e.AddRelay<IScorer, ScorerRelay>(o => new ScorerRelay(o));
            return e.Parse(code).Run();
        }

        [Theory]
        // an abstract host base: the host calls the script's override through the relay; the script reads the base's field
        [InlineData("class Sq : Shape { public double S; public Sq(double s) { S = s; Tag = \"sq\"; } public override double Area() => S * S; } var l = new List<Shape> { new Sq(2), new Sq(3) }; Shape.Total(l)", 13.0)]
        [InlineData("class Sq : Shape { public override double Area() => 4; } Shape s = new Sq(); s.Describe()", "shape:4")]
        [InlineData("class Sq : Shape { public override double Area() => 4; public override string Describe() => \"<\" + base.Describe() + \">\"; } Shape s = new Sq(); s.Describe()", "<shape:4>")]
        // a host base with a constructor argument and virtual methods; non-virtual base methods call back the override
        [InlineData("class Gob : Enemy { public Gob() : base(10) { } public override int Damage(int x) => x * 3; } var g = new Gob(); g.Hit(2); g.Hp", 4)]
        [InlineData("class Gob : Enemy { public Gob() : base(10) { } public override int Damage(int x) => base.Damage(x) + 100; } new Gob().Twice()", 202)]
        [InlineData("class Gob : Enemy { public Gob() : base(10) { } public int Heal() { Hp += 5; return Hp; } } var g = new Gob(); g.Heal() + g.Damage(7)", 22)]
        [InlineData("class Gob : Enemy { public Gob(int h) : base(h) { } } class Orc : Gob { public Orc() : base(50) { } public override int Damage(int x) => 9; } Enemy e = new Orc(); e.Hit(1); e.Hp", 41)]
        // passed out and cast back: the same script object
        [InlineData("class Gob : Enemy { public int Id = 7; public Gob() : base(1) { } } var g = new Gob(); var back = (Gob)Host.Pass(g); back.Id + (ReferenceEquals(back, g) ? 100 : 0)", 107)]
        // a host interface
        [InlineData("class Sc : IScorer { public int K = 3; public int Score(int x) => x * K; } Host.Use(new Sc(), 5)", 16)]
        public void Relays(string code, object expected) => Assert.Equal(expected, Run(code));

        [Fact]
        public void UnregisteredBaseIsAnError()
        {
            var e = new SlimScript();
            e.Namespaces.Add("SlimCs.Tests");
            var ex = Assert.Throws<SlimCsException>(() => e.Parse("class Gob : Enemy { public Gob() : base(10) { } } 0"));
            Assert.Contains("AddRelay", ex.Message);
        }
    }
}
