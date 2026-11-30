// Calls from the host into a script class through a generated relay (SlimCs.Generator: Relay_Mover):
// a plain virtual call and a ref one (the relay's reused Ref<int> cell) per iteration
[assembly: SlimCs.SlimCsRelay(typeof(SlimCs.PerfTests.Mover))]

namespace SlimCs.PerfTests
{
    public abstract class Mover
    {
        public abstract int Step(int x);
        public virtual void Bump(ref int x) => x += 1;

        public static long Drive(Mover m, int n)
        {
            long s = 0; int b = 0;
            for (int i = 0; i < n; i++) { s += m.Step(i); m.Bump(ref b); }
            return s + b;
        }
    }

    public sealed class NativeMover : Mover
    {
        public override int Step(int x) => x & 7;
        public override void Bump(ref int x) => x += 2;
    }

    public static class RelayBench
    {
        public const int N = 100_000;
        public const string Script = "class M : Mover { public override int Step(int x) => x & 7; public override void Bump(ref int x) { x += 2; } } (Mover)new M()";

        public static Mover Make()
        {
            var e = new SlimScript();
            e.Namespaces.Add("SlimCs.PerfTests");
            SlimCs.Generated.SlimCsRelays.Register(e);
            return (Mover)e.Parse(Script).Run()!;
        }
    }
}
