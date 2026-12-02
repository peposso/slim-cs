namespace SlimCs.Tests
{
    /// <summary>Static properties (getter bodies: Class.get_Name calls; auto: static fields) and static fields used above their class.</summary>
    public class StaticMemberTests
    {
        [Theory]
        [InlineData("class R { public int V; static R _null = new R { V = 5 }; public static R Null { get { return _null; } } public static int Twice => _null.V * 2; public static int Count { get; set; } = 3; public static int Sum() => Null.V + Twice + Count; } R.Count = 10; return (R.Null.V + R.Twice + R.Count) * 1000 + R.Sum();", 25025)]
        [InlineData("class A { public int F() => B.X + B.Y + B.Z; } class B { public static int X = 1; public static int Y { get; set; } = 2; public static int Z => X * 10; } return new A().F();", 13)]
        [InlineData("int Use() => R.Count; class R { public static int Count = 3; } return Use();", 3)]
        [InlineData("class R { public static int N { get; private set; } public static void Bump() => N++; } R.Bump(); R.Bump(); return R.N;", 2)]
        [InlineData("class R { static int _n = 4; public static int N { get => _n; } } return R.N;", 4)]
        public void Works(string code, int expected) => Assert.Equal(expected, SlimScript.Run(code));
    }
}
