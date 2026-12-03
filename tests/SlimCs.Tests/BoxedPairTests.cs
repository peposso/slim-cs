namespace SlimCs.Tests;

/// <summary>Key / Value of a boxed KeyValuePair (one holding references): an invoker on the box (V.Self), not reflection.</summary>
public class BoxedPairTests
{
    const string U = "using System; using System.Collections.Generic; using System.Linq; ";

    [Theory]
    [InlineData("var d = new Dictionary<string, int> { [\"a\"] = 1, [\"b\"] = 2 }; string s = \"\"; foreach (var kv in d) s += kv.Key + kv.Value; return s;", "a1b2")]
    [InlineData("class E { public int Hp; } var d = new Dictionary<string, E> { [\"a\"] = new E { Hp = 3 } }; string s = \"\"; foreach (var kv in d) s += kv.Key + kv.Value.Hp; return s;", "a3")]
    [InlineData("var d = new Dictionary<int, string> { [7] = \"x\" }; var kv = d.First(); return kv.Value + kv.Key;", "x7")]
    [InlineData("var d = new Dictionary<string, DateTime> { [\"y\"] = new DateTime(2000, 1, 2) }; foreach (var kv in d) return kv.Key + kv.Value.Day; return \"\";", "y2")]
    [InlineData("var d = new Dictionary<string, (int, string)> { [\"t\"] = (1, \"u\") }; foreach (var kv in d) return kv.Key + kv.Value.Item2; return \"\";", "tu")]
    [InlineData("enum K { A, B } var d = new Dictionary<K, List<int>> { [K.B] = new List<int> { 4 } }; foreach (var kv in d) return kv.Key + \"\" + kv.Value[0]; return \"\";", "B4")]
    public void Reads(string code, string expected) => Assert.Equal(expected, SlimScript.Run(U + code)!.ToString());
}
