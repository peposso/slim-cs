using System.Collections.Generic;

namespace SlimCs.Tests
{
    /// <summary>A host generic type with every way to hand back its T.</summary>
    public class Holder<T>
    {
        public T Item = default!;
        public T[] Items = System.Array.Empty<T>();
        public List<T> List = new List<T>();
        public T Prop { get => Item; set => Item = value; }
        public T Get() => Item;
        public bool TryGet(out T v) { v = Item; return v != null; }
        public KeyValuePair<string, T> Pair() => new KeyValuePair<string, T>("k", Item);
        [System.Runtime.CompilerServices.IndexerName("At")] public T this[int i] => Items[i];
    }

    public static class HolderOps
    {
        public static Holder<T> Of<T>(T x) => new Holder<T> { Item = x, Items = new[] { x }, List = new List<T> { x } };
        public static T Pass<T>(T x) => x;
        public static T Make<T>(System.Func<T> f) => f();
    }

    /// <summary>Script classes as type arguments of any host generic type: members returning T give the script type.</summary>
    public class ScriptTypeArgTests
    {
        const string Head = "using System; using System.Collections.Generic; using System.Threading.Tasks; using System.Runtime.CompilerServices; using SlimCs.Tests; class E { public int Hp = 7; public int Hit() => Hp + 1; } struct P { public int X; } ";

        [Theory]
        [InlineData("var h = new Holder<E>(); h.Item = new E(); return h.Item.Hp;", 7)]
        [InlineData("var h = HolderOps.Of(new E()); return h.Items[0].Hp + h.List[0].Hit();", 15)]
        [InlineData("var h = HolderOps.Of(new E()); return h.Prop.Hp + h.Get().Hp + h[0].Hp;", 21)]
        [InlineData("var h = HolderOps.Of(new E()); h.TryGet(out var e); return e.Hp;", 7)]
        [InlineData("var h = HolderOps.Of(new E()); return h.Pair().Value.Hp;", 7)]
        [InlineData("return HolderOps.Pass(new E()).Hit();", 8)]
        [InlineData("return HolderOps.Make(() => new E()).Hp;", 7)]
        [InlineData("var h = new Holder<List<E>>(); h.Item = new List<E> { new E() }; return h.Item[0].Hp;", 7)]
        [InlineData("var b = new StrongBox<E>(new E()); b.Value.Hp = 2; return b.Value.Hit();", 3)]
        [InlineData("return Task.FromResult(new E()).Result.Hp;", 7)]
        [InlineData("return Task.Run(() => new E()).Result.Hp;", 7)]
        [InlineData("return Tuple.Create(new E(), 3).Item1.Hp;", 7)]
        [InlineData("return Tuple.Create(new List<E> { new E() }).Item1[0].Hp;", 7)]
        [InlineData("var a = new[] { new E() }; return Array.Find(a, x => x.Hp > 0).Hp;", 7)]
        [InlineData("var d = new Dictionary<int, StrongBox<E>>(); d[1] = new StrongBox<E>(new E()); return d[1].Value.Hp;", 7)]
        [InlineData("var b = new StrongBox<P>(new P { X = 3 }); return b.Value.X;", 3)]
        [InlineData("var h = new Holder<P>(); h.Item = new P { X = 5 }; return h.Item.X + h.Get().X + h.Prop.X;", 15)]
        [InlineData("return HolderOps.Of(new P { X = 2 }).Items[0].X + Task.FromResult(new P { X = 4 }).Result.X;", 6)]
        [InlineData("var d = new Dictionary<string, E> { [\"a\"] = new E() }; return System.Linq.Enumerable.First(d).Value.Hp;", 7)]
        [InlineData("var d = new Dictionary<string, E> { [\"a\"] = new E() }; foreach (var kv in System.Linq.Enumerable.ToList(d)) return kv.Value.Hit(); return 0;", 8)]
        public void ScriptTypeComesBack(string code, int expected) => Assert.Equal(expected, SlimScript.Run(Head + code));
    }
}
