using SlimCs;
using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using Xunit;

namespace SlimCs.Tests;

/// <summary>An awaitable the test completes by hand (on its own thread): continuations run in Complete.</summary>
public sealed class Gate
{
    readonly List<Action> _conts = new List<Action>();
    public bool Done; public int Value;
    public GateAwaiter GetAwaiter() => new GateAwaiter(this);
    public void Add(Action a) => _conts.Add(a);
    public void Complete(int v)
    {
        Done = true; Value = v;
        var cs = _conts.ToArray(); _conts.Clear();
        foreach (var c in cs) c();
    }
}

/// <summary>A struct awaiter (as UniTask's): the script calls IsCompleted / OnCompleted / GetResult on a copy.</summary>
public readonly struct GateAwaiter : INotifyCompletion
{
    readonly Gate _g;
    public GateAwaiter(Gate g) { _g = g; }
    public bool IsCompleted => _g.Done;
    public void OnCompleted(Action a) => _g.Add(a);
    public int GetResult() => _g.Value;
}

/// <summary>
/// One thread's message loop as a SynchronizationContext (as Unity's main thread): awaits come back here, never on another
/// thread while the script runs.
/// </summary>
public sealed class OneThread : System.Threading.SynchronizationContext
{
    readonly System.Collections.Concurrent.BlockingCollection<(System.Threading.SendOrPostCallback, object?)> _q = new();
    public override void Post(System.Threading.SendOrPostCallback d, object? state) => _q.Add((d, state));
    public override void Send(System.Threading.SendOrPostCallback d, object? state) => d(state);

    /// <summary>Runs f with this context, then its messages until the Task f returned completes.</summary>
    public static Task Pump(Func<object?> f)
    {
        var prev = Current;
        var ctx = new OneThread();
        SetSynchronizationContext(ctx);
        try
        {
            var t = (Task)f()!;
            var until = DateTime.UtcNow.AddSeconds(5);
            while (!t.IsCompleted)
            {
                // (Task.Run: the work is on the pool, nothing comes here: look at the Task again now and then)
                if (ctx._q.TryTake(out var m, 10)) m.Item1(m.Item2);
                else if (DateTime.UtcNow > until) throw new TimeoutException("not completed in 5 s");
            }
            return t;
        }
        finally { SetSynchronizationContext(prev); }
    }
}

/// <summary>async / await (CompilerAsync / ScriptAsync): the same values as C#.</summary>
public class AsyncTests
{
    [Theory]
    [InlineData("async Task<int> F(int x) { return x * 2; } F(21)", 42)]
    [InlineData("async Task<int> F() { int a = await Task.FromResult(20); return a + 1; } F()", 21)]
    [InlineData("async Task<int> F() => await Task.FromResult(4) * 10; F()", 40)]
    // stops for real (Task.Delay / Task.Yield come back through the context)
    [InlineData("async Task<int> F() { int s = 0; for (int i = 0; i < 3; i++) { await Task.Delay(1); s += i; } return s; } F()", 3)]
    // awaits inside an expression: its temps survive the stop
    [InlineData("async Task<int> G(int v) { await Task.Yield(); return v; } async Task<int> F() { return 1 + await G(2) * 10 + await G(3); } F()", 24)]
    // a catch around an await of a failing Task
    [InlineData("async Task F() { await Task.Yield(); throw new InvalidOperationException(\"x\"); } async Task<int> G() { try { await F(); } catch (InvalidOperationException) { return 7; } return 0; } G()", 7)]
    [InlineData("async Task<string> F(string s) { var t = s; await Task.Delay(1); return t + \"!\"; } async Task<int> G() => await F(\"a\") == \"a!\" ? 1 : 0; G()", 1)]
    // finally runs before the result
    [InlineData("int n = 0; async Task<int> F() { try { await Task.Delay(1); return 5; } finally { n = 9; } } async Task<int> H() { int v = await F(); return v + n; } H()", 14)]
    // recursion: each call its own state
    [InlineData("async Task<int> Fib(int n) { if (n < 2) return n; await Task.Yield(); return await Fib(n - 1) + await Fib(n - 2); } Fib(10)", 55)]
    // async lambdas: by the delegate type (Func<Task<int>>), or Task / Task<T> from the body (Task.Run)
    [InlineData("Func<Task<int>> f = async () => { await Task.Yield(); return 5; }; f()", 5)]
    [InlineData("Func<int, Task<int>> f = async x => await Task.FromResult(x) * 2; f(21)", 42)]
    [InlineData("Task.Run(async () => { await Task.Delay(1); return 8; })", 8)]
    // each iteration's variables, read by continuations that run after the loop ended
    [InlineData("var ts = new List<Task<int>>(); foreach (var k in new[] { 1, 2, 3 }) { int sq = k * k; Func<Task<int>> f = async () => { await Task.Yield(); return sq * 10 + k; }; ts.Add(f()); } async Task<int> All() { int s = 0; foreach (var t in ts) s += await t; return s; } All()", 146)]
    [InlineData("var ts = new List<Task<int>>(); for (int i = 0; i < 3; i++) { int j = i; ts.Add(((Func<Task<int>>)(async () => { await Task.Yield(); j += 100; await Task.Yield(); return j; }))()); } async Task<int> All() { int s = 0; foreach (var t in ts) s += await t; return s; } All()", 303)]
    // async void lambdas given to a method that keeps no delegate still go on later
    [InlineData("int total = 0; var gate = new TaskCompletionSource<int>(); new List<int> { 1, 2 }.ForEach(async x => { int y = x * 10; total += await gate.Task + y; }); gate.SetResult(1); async Task<int> F() { await Task.Yield(); return total; } F()", 32)]
    public void Values(string src, int expected)
    {
        Assert.Equal(expected, ((Task<int>)OneThread.Pump(() => SlimScript.Run(src))).Result);
        Assert.Equal(expected, ((Task<int>)OneThread.Pump(() => SlimScript.Compile<int, Task<int>>("n0", src)(0))).Result);
    }

    [Fact]
    public void FaultedTask()
    {
        var t = OneThread.Pump(() => SlimScript.Run("async Task F() { await Task.Yield(); throw new InvalidOperationException(\"x\"); } F()"));
        Assert.True(t.IsFaulted);
        Assert.IsType<InvalidOperationException>(t.Exception!.InnerException);
    }

    [Fact]
    public void Interleaved()
    {
        var e = new SlimScript();
        var g1 = new Gate(); var g2 = new Gate();
        e.SetGlobal("g1", g1); e.SetGlobal("g2", g2);
        e.Namespaces.Add("SlimCs.Tests");
        var p = e.Parse("async Task<int> W(Gate a, Gate b, int k) { int acc = k * 100; acc += await a; acc += await b * 2; return acc; } new[] { W(g1, g2, 1), W(g2, g1, 2) }");
        var ts = (Task<int>[])p.Run()!;
        Assert.False(ts[0].IsCompleted);
        g1.Complete(5);  // W1: 105, now waits for g2
        Assert.False(ts[0].IsCompleted);
        g2.Complete(7);  // W2 (first in g2's list): 207 + g1 done (5 * 2) = 217; W1: 105 + 14 = 119
        Assert.Equal(119, ts[0].Result);
        Assert.Equal(217, ts[1].Result);
    }

    [Fact]
    public void AsyncVoidAndTask()
    {
        var e = new SlimScript();
        e.Namespaces.Add("SlimCs.Tests");
        var g = new Gate();
        e.SetGlobal("g", g);
        var p = e.Parse("int hits = 0; async void V(Gate x) { hits += await x; } async Task T(Gate x) { hits += 1; await x; hits += 10; } V(g); var t = T(g); t");
        var t = (Task)p.Run()!;
        Assert.False(t.IsCompleted);
        g.Complete(100);
        Assert.True(t.IsCompletedSuccessfully);
        Assert.Equal(111, p.Evaluate<int>("hits"));
    }

    [Fact]
    public void FromTheHost()
    {
        var p = new SlimScript().Parse("async Task<int> F(int x) { await Task.Delay(1); return x + 1; }");
        p.Run();
        var f = p.Evaluate<Func<int, Task<int>>>("F")!;
        Assert.Equal(6, ((Task<int>)OneThread.Pump(() => f(5))).Result);
    }

    [Theory]
    [InlineData("int F() { return await Task.FromResult(1); } 0")]
    [InlineData("async int F() { return 1; } 0")]
    [InlineData("Func<int> f = () => await Task.FromResult(1); 0")]
    public void Errors(string src) => Assert.Throws<SlimCsException>(() => SlimScript.Run(src));
}
