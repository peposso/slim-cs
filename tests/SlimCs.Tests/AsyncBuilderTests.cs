using SlimCs;
using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using Xunit;

namespace SlimCs.Tests;

/// <summary>A UniTask-like promise: made by the builder the first time the body stops (AwaitOnCompleted), as UniTask's.</summary>
public sealed class LazyPromise<T>
{
    readonly List<Action> _conts = new List<Action>();
    T _r = default!; Exception? _ex;
    public bool Done;
    public void SetResult(T r) { _r = r; Finish(); }
    public void SetException(Exception e) { _ex = e; Finish(); }
    void Finish() { Done = true; var cs = _conts.ToArray(); _conts.Clear(); foreach (var c in cs) c(); }
    public void Add(Action a) { if (Done) a(); else _conts.Add(a); }
    public T Result() => _ex != null ? throw _ex : _r;
}

[AsyncMethodBuilder(typeof(LazyBuilder<>))]
public readonly struct LazyTask<T>
{
    readonly LazyPromise<T>? _p; readonly T _v;
    public LazyTask(T v) { _p = null; _v = v; }
    public LazyTask(LazyPromise<T> p) { _p = p; _v = default!; }
    public bool IsCompleted => _p == null || _p.Done;
    public Awaiter GetAwaiter() => new Awaiter(this);
    public readonly struct Awaiter : ICriticalNotifyCompletion
    {
        readonly LazyTask<T> _t;
        public Awaiter(LazyTask<T> t) { _t = t; }
        public bool IsCompleted => _t.IsCompleted;
        public T GetResult() => _t._p == null ? _t._v : _t._p.Result();
        public void OnCompleted(Action a) => _t._p!.Add(a);
        public void UnsafeOnCompleted(Action a) => _t._p!.Add(a);
    }
}

public struct LazyBuilder<T>
{
    LazyPromise<T>? _runner; T _result; Exception? _ex;
    public static LazyBuilder<T> Create() => default;
    public void Start<TSM>(ref TSM sm) where TSM : IAsyncStateMachine => sm.MoveNext();
    public LazyTask<T> Task => _runner != null ? new LazyTask<T>(_runner) : _ex != null ? throw _ex : new LazyTask<T>(_result);
    public void SetResult(T r) { if (_runner != null) _runner.SetResult(r); else _result = r; }
    public void SetException(Exception e) { if (_runner != null) _runner.SetException(e); else _ex = e; }
    public void AwaitOnCompleted<TA, TSM>(ref TA a, ref TSM sm) where TA : INotifyCompletion where TSM : IAsyncStateMachine { _runner ??= new LazyPromise<T>(); a.OnCompleted(sm.MoveNext); }
    public void AwaitUnsafeOnCompleted<TA, TSM>(ref TA a, ref TSM sm) where TA : ICriticalNotifyCompletion where TSM : IAsyncStateMachine { _runner ??= new LazyPromise<T>(); a.UnsafeOnCompleted(sm.MoveNext); }
    public void SetStateMachine(IAsyncStateMachine sm) { }
}

/// <summary>async functions returning a type with an AsyncMethodBuilder (ValueTask, UniTask, Awaitable, ...).</summary>
public class AsyncBuilderTests
{
    [Theory]
    [InlineData("async ValueTask<int> F() { await Task.Yield(); return 3; } async Task<int> G() => await F() * 2; G()", 6)]
    [InlineData("async ValueTask<int> F(int x) { return x + 1; } async Task<int> G() => await F(4); G()", 5)]
    [InlineData("int n = 0; async ValueTask F() { await Task.Yield(); n = 5; } async Task<int> G() { await F(); return n; } G()", 5)]
    [InlineData("async ValueTask<int> F() { await Task.Yield(); throw new InvalidOperationException(); } async Task<int> G() { try { return await F(); } catch (InvalidOperationException) { return 11; } } G()", 11)]
    [InlineData("Func<ValueTask<int>> f = async () => { await Task.Yield(); return 9; }; async Task<int> G() => await f(); G()", 9)]
    public void ValueTasks(string src, int expected)
    {
        Assert.Equal(expected, ((Task<int>)OneThread.Pump(() => SlimScript.Run(src))).Result);
    }

    [Fact]
    public void UniTaskLike()
    {
        var e = new SlimScript();
        e.Namespaces.Add("SlimCs.Tests");
        var g = new Gate();
        e.SetGlobal("g", g);
        // stops (the builder makes its promise then) / completes at once (no promise: the value)
        var p = e.Parse("async LazyTask<int> F(Gate x) { int a = await x; await x; return a + 1; } async LazyTask<int> Now() { return 7; } async LazyTask<int> Both(Gate x) { return await F(x) * 100 + await Now(); } new object[] { F(g), Now(), Both(g) }");
        var r = (object[])p.Run()!;
        var f = (LazyTask<int>)r[0]; var now = (LazyTask<int>)r[1]; var both = (LazyTask<int>)r[2];
        Assert.False(f.IsCompleted);
        Assert.True(now.IsCompleted);
        Assert.Equal(7, now.GetAwaiter().GetResult());
        g.Complete(41);
        Assert.True(f.IsCompleted);
        Assert.Equal(42, f.GetAwaiter().GetResult());
        Assert.True(both.IsCompleted);
        Assert.Equal(4207, both.GetAwaiter().GetResult());
    }
}
