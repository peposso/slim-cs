using System;
using System.Linq;
using System.Threading;

namespace SlimCs.PerfTests
{
    /// <summary>
    /// Probe (row Probe.Stack): does RuntimeHelpers.TryEnsureSufficientExecutionStack stop a deep expression on IL2CPP
    /// (a SlimCsException instead of a crash), and how deep can each kind of chain go on a 1 MB stack with the depth limit
    /// lifted (the stack the compiler takes per level). docs/USAGE.md (limits)
    /// </summary>
    public static class StackProbe
    {
        static string R(string s, int n) => string.Concat(Enumerable.Repeat(s, n));

        static string Source(string kind, int n) => kind switch
        {
            "add" => "1" + R("+1", n),
            "member" => "var s = \"x\"; s" + R(".ToString()", n),
            "index" => "var a = new int[1]; a" + R("[0]", n),
            "ternary" => "var b = true; " + R("b ? 1 : ", n) + "0",
            _ => "int x = 0; " + R("x = ", n) + "1",
        };

        static readonly string[] Kinds = { "add", "member", "index", "ternary", "assign" };

        static void Log(string m) => UnityEngine.Debug.Log("Probe.Stack step: " + m);

        /// <summary>"ok" (or an error other than the stack), "stack" (the stack check fired), or the exception's type.</summary>
        static string Try(string src)
        {
            try { new SlimScript { MaxExpressionDepth = int.MaxValue }.Parse(src); return "ok"; }
            catch (SlimCsException e) { return e.Message.Contains("スタック") ? "stack" : "ok"; /* (`a[0][0]` of an int: a type error, compiled that far) */ }
            catch (Exception e) { return e.GetType().Name; }
        }

        static string OnThread(int kb, Func<string> f)
        {
            string r = "?";
            var t = new Thread(() => { try { r = f(); } catch (Exception e) { r = e.GetType().Name; } }, kb * 1024);
            t.Start(); t.Join();
            return r;
        }

        public static string Run()
        {
            var sb = new System.Text.StringBuilder("Probe.Stack:");
            Log("main 50: " + Try(Source("add", 50)));
            Log("thread 1MB 50: " + OnThread(1024, () => Try(Source("add", 50))));
            // the deepest chain (step 10) that compiles before the stack budget stops it (bytes per level: 512 KB / n)
            foreach (var k in Kinds)
            {
                var last = OnThread(1024, () =>
                {
                    int ok = 0;
                    for (int n = 20; n <= 4000; n += 10) { if (n % 100 == 0) Log(k + " " + n); if (Try(Source(k, n)) != "ok") break; ok = n; }
                    return ok.ToString();
                });
                sb.Append($" {k}={last}");
                Log(k + " max " + last);
            }
            // 20000 levels: a 1 MB thread (twice Compiler.StackBudget) and the main thread
            foreach (var k in Kinds)
            {
                var a = OnThread(1024, () => Try(Source(k, 20000))); Log(k + " 20000 1MB " + a);
                var b = Try(Source(k, 20000)); Log(k + " 20000 main " + b);
                sb.Append($" | {k} 20000: 1MB={a} main={b}");
            }
            return sb.ToString();
        }
    }
}
