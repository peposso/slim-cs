// Which path each host call of a script takes (CallW: generated wrapper, CallD: invoker, CallR: reflection) and how
// often it runs, for a host-generics workload and (when generated) MiniScript's suite. SlimCs must be built with
// SLIMCS_PROF: dotnet run -c Release -p:DefineConstants=SLIMCS_PROF --project tools/hostprof
using System; using System.Linq; using System.Reflection; using SlimCs;
static class P
{
    const string Generic = @"
using System.Collections.Generic; using System.Linq; using System.Text;
enum Kind { A, B, C }
class E { public int Hp; public Kind K; public E(int h) { Hp = h; K = (Kind)(h % 3); } }
long r = 0;
for (int it = 0; it < n; it++)
{
    var l = new List<E>(); for (int i = 0; i < 100; i++) l.Add(new E(i));
    var d = new Dictionary<string, E>(); foreach (var e in l) d[""k"" + (e.Hp & 15)] = e;
    var ks = new List<Kind>(); foreach (var e in l) ks.Add(e.K);
    var byKind = new Dictionary<Kind, int>(); foreach (var k in ks) { byKind.TryGetValue(k, out var c); byKind[k] = c + 1; }
    var hs = new HashSet<int>(); foreach (var e in l) hs.Add(e.Hp & 31);
    var q = new Queue<E>(l); while (q.Count > 50) q.Dequeue();
    var st = new Stack<int>(); for (int i = 0; i < 50; i++) st.Push(i); while (st.Count > 0) r += st.Pop();
    var sb = new StringBuilder(); foreach (var kv in d) sb.Append(kv.Key).Append(kv.Value.Hp);
    r += l.Where(e => e.Hp > 50).Count() + l.Max(e => e.Hp) + d.Values.Sum(e => e.Hp) + hs.Count + q.Peek().Hp + sb.Length + byKind[Kind.B];
    if (d.TryGetValue(""k3"", out var x)) r += x.Hp;
    r += l.IndexOf(l[10]) + (l.Contains(l[5]) ? 1 : 0) + d.ContainsKey(""k1"").GetHashCode() + ks.Count(k => k == Kind.C);
    var sorted = l.OrderBy(e => -e.Hp).Take(3).ToList(); r += sorted[0].Hp;
}
return r;";

    static void Report(string title, Action run)
    {
        run(); // warm
        Prof.Reset();
        run();
        long total = 0; for (int i = 0; i < 1024; i++) total += Prof.Ops[i];
        double tickAll = 0; for (int i = 0; i < 1024; i++) tickAll += Prof.Ticks[i] - Prof.Ops[i] * Prof.Overhead;
        Console.WriteLine($"\n==== {title}: {total:N0} ops");
        foreach (var (name, op) in new[] { ("CallW", Op("CallW")), ("CallD", Op("CallD")), ("CallR", Op("CallR")) })
            Console.WriteLine($"  {name}: {Prof.Ops[op],10:N0} runs, {100.0 * (Prof.Ticks[op] - Prof.Ops[op] * Prof.Overhead) / tickAll,5:F1}% of time");
        var rows = Prof.Objs.Select(kv => (Count: kv.Value, Tier: Tier(kv.Key), What: Describe(kv.Key)))
            .Concat(Prof.Fns.Select(kv => (Count: kv.Value, Tier: "W", What: Prof.FnMethods.TryGetValue(kv.Key, out var m) ? Sig(m) : "?")))
            .GroupBy(x => (x.Tier, x.What)).Select(g => (Count: g.Sum(x => x.Count), g.Key.Tier, g.Key.What))
            .OrderByDescending(x => x.Count).Take(40);
        foreach (var x in rows) Console.WriteLine($"  {x.Count,10:N0}  {x.Tier,-12} {x.What}");
    }
    static int Op(string n) => (int)typeof(SlimScript).Assembly.GetType("SlimCs.Op")!.GetField(n)!.GetValue(null)!;
    static string Tier(object o) => o.GetType().Name == "CallSite" ? "R(reflect)" : "D:" + o.GetType().Name.Split('`')[0];
    static string Describe(object o)
    {
        if (o.GetType().Name == "CallSite")
        {
            var m = (MethodBase)o.GetType().GetField("Method")!.GetValue(o);
            var f = (FieldInfo)o.GetType().GetField("Field")!.GetValue(o);
            return m != null ? Sig(m) : f != null ? "field " + f.DeclaringType!.Name + "." + f.Name + " : " + f.FieldType.Name : "?";
        }
        return Prof.ObjMethods.TryGetValue(o, out var mm) ? Sig(mm) : "? " + o.GetType().Name;
    }
    static string TN(Type t) => t.IsGenericType ? t.Name.Split('`')[0] + "<" + string.Join(",", t.GetGenericArguments().Select(TN)) + ">" : t.Name;
    static string Sig(MethodBase m) => TN(m.DeclaringType!) + "." + m.Name + (m is MethodInfo mi && mi.IsGenericMethod ? "<" + string.Join(",", mi.GetGenericArguments().Select(TN)) + ">" : "") + "(" + string.Join(",", m.GetParameters().Select(p => TN(p.ParameterType))) + ")";

    static void Main()
    {
        Prof.Calibrate();
        var g = SlimScript.Compile<int, long>("n", Generic);
        Report("host generics (micro, n=20)", () => g(20));
if (typeof(P).Assembly.GetType("SlimCs.Workloads.MiniScriptBench") is Type mb) // (compiled in when generated)
        {
            string suite = (string)mb.GetField("Suite")!.GetValue(null)!;
            var ms = SlimScript.Compile<string, long>("suite", (string)mb.GetField("Script")!.GetValue(null)!);
            Report("MiniScript suite", () => ms(suite));
        }
    }
}
