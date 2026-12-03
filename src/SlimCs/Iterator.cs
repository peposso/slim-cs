#if !SLIMCS // the runtime: not read by SlimCs itself (a script compiler uses the host's)
using System;
using System.Collections;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;

namespace SlimCs
{
    /// <summary>
    /// A script function that stops and goes on later: an iterator (yield) or an async function (await). The function's region
    /// of the frame (its parameters, locals and temps) is the state: copied out when it stops, copied back in to go on. What
    /// the region held before (a call of the function running, closures of its last call) is put back after, as a recursive
    /// call's is (LambdaInfo.Save / Restore): several of one function can be stopped at once, and run nested or interleaved.
    /// The body runs in a VM loop of its own from where it stopped (Compiler.Iterators / Compiler.Async).
    /// </summary>
    [Unity.IL2CPP.CompilerServices.Il2CppSetOption(Unity.IL2CPP.CompilerServices.Option.NullChecks, false)]
    [Unity.IL2CPP.CompilerServices.Il2CppSetOption(Unity.IL2CPP.CompilerServices.Option.ArrayBoundsChecks, false)]
    internal abstract unsafe class ScriptCo
    {
        protected LambdaInfo Info = null!;
        int* _code; byte* _s; object?[] _refs = null!; object?[] _pool = null!; // the frame (Refs keeps it alive)
        protected int ItSlot;
        protected int State; // the code offset to go on from; -1: done
        protected byte[] V = null!; protected object?[] R = null!; // the region while stopped
        Env?[]? _envs; // a closure's (an async lambda's): the scope instances it captured, put in the slots for each step

        /// <summary>A new one of info's function, the region as the call left it (made by MkIter / MkAsync).</summary>
        protected static ScriptCo New(LambdaInfo info, int* code, byte* s, object?[] refs, object?[] pool, int itSlot)
        {
            var proto = (ScriptCo)(info.IterProto ??= Activator.CreateInstance(info.IterType!)!);
            var it = (ScriptCo)proto.MemberwiseClone();
            it.Info = info; it._code = code; it._s = s; it._refs = refs; it._pool = pool; it.ItSlot = itSlot;
            it.State = info.IterEntry;
            if (info.Envs is { } ls)
            {
                // the instances the call ran with (Lam.Invoke made them the slots' Envs): later steps run with them again
                it._envs = new Env?[ls.Length];
                for (int i = 0; i < ls.Length; i++) it._envs[i] = refs[ls[i].EnvSlot] as Env;
            }
            return it;
        }

        protected void Snapshot()
        {
            var info = Info;
            V = new byte[info.ValSize]; R = new object?[info.RefSize];
            fixed (byte* v = V) Unsafe.CopyBlockUnaligned(v, _s + info.ValBase, (uint)info.ValSize);
            Array.Copy(_refs, info.RefBase, R, 0, info.RefSize);
        }

        protected void Resume(int resume) => State = resume;
        public void End() => State = -1;

        /// <summary>Runs the body from State until it stops (State: where to go on) or ends (State -1). Exceptions pass on.</summary>
        protected bool First; // the first step of an async function: in place (the call's region is the frame's now)

        protected void Step()
        {
            if (First) { First = false; StepInPlace(); return; }
            if (_envs == null) { Step2(); return; }
            // as Lam.RunSwapped: the captured instances' values into the slots (what the slots held is put back after)
            byte* s = _s; var refs = _refs; var envs = _envs;
            var prev = new Env?[envs.Length]; var keeps = new Env?[envs.Length];
            for (int i = 0; i < envs.Length; i++)
            {
                var e = envs[i];
                if (e == null) continue;
                int slot = e.L.EnvSlot;
                var cur = refs[slot] as Env;
                prev[i] = cur;
                if (ReferenceEquals(cur, e)) { if (e.Closed) e.Open(s, refs); continue; }
                if (cur != null && !cur.Closed) cur.Close(s, refs);
                else { keeps[i] = e.L.TakeSpare(); keeps[i]!.Close(s, refs); }
                e.Open(s, refs); refs[slot] = e;
            }
            try { Step2(); }
            finally
            {
                for (int i = envs.Length - 1; i >= 0; i--)
                {
                    var e = envs[i];
                    if (e == null || ReferenceEquals(prev[i], e)) continue;
                    int slot = e.L.EnvSlot;
                    if (ReferenceEquals(refs[slot], e) && !e.Closed) e.Close(s, refs);
                    refs[slot] = prev[i];
                    if (keeps[i] is Env k) { k.Open(s, refs); e.L.Spare = k; }
                    else prev[i]!.Open(s, refs);
                }
            }
        }

        /// <summary>
        /// The first step, run by the call itself (MkAsync): the region holds the call's parameters already and is the call's own
        /// (it returns after), so no copies in, none back; only when it stops is the region copied out.
        /// </summary>
        void StepInPlace()
        {
            var info = Info;
            byte* s = _s; var refs = _refs;
            refs[ItSlot] = this;
            var f = Unsafe.As<Frame>(refs[refs.Length - 1]!);
            int height = f.StackOffset;
            int at = State;
            State = -1;
            f.PushHost();
            try { if (info.Eh == null) Vm.Exec(_code, s, refs, _pool, at); else Vm.ExecEh(_code, s, refs, _pool, at, info.Eh, info.Entry); }
            catch { f.DisposeLoops(*(int*)(s - 24), height + 2, info.Entry, _pool); f.Unwind(height); throw; }
            if (State >= 0) { refs[ItSlot] = null; Snapshot(); }
        }

        void Step2()
        {
            var info = Info;
            if (info.Disposed) ScriptProgram.ThrowDisposed();
            byte* s = _s; var refs = _refs;
            // what the region holds now (a running call of the function) is put back after. Not running and no Envs (closures
            // of its last call read the region): nobody needs it, no copy (the others that are stopped keep their own)
            var sv = *(int*)(s + info.BusySlot) != 0 || info.EnvSlots != null ? info.Save(s, refs, info.ValSize, info.RefSize, true) : null;
            try
            {
                fixed (byte* v = V) Unsafe.CopyBlockUnaligned(s + info.ValBase, v, (uint)info.ValSize);
                Array.Copy(R, 0, refs, info.RefBase, info.RefSize);
                refs[ItSlot] = this;
                *(int*)(s + info.BusySlot) = 1; // running: a call of the function from its body saves the region (recursion)
                var f = Unsafe.As<Frame>(refs[refs.Length - 1]!);
                int height = f.StackOffset;
                int at = State;
                State = -1; // (an exception ends it; IterYield / AsyncAwait set where to go on)
                f.PushHost();
                try { if (info.Eh == null) Vm.Exec(_code, s, refs, _pool, at); else Vm.ExecEh(_code, s, refs, _pool, at, info.Eh, info.Entry); }
                catch { f.DisposeLoops(*(int*)(s - 24), height + 2, info.Entry, _pool); f.Unwind(height); throw; }
                if (State >= 0)
                {
                    refs[ItSlot] = null;
                    fixed (byte* v = V) Unsafe.CopyBlockUnaligned(v, s + info.ValBase, (uint)info.ValSize);
                    Array.Copy(refs, info.RefBase, R, 0, info.RefSize);
                }
                else { V = Array.Empty<byte>(); R = Array.Empty<object?>(); } // done: the state goes
            }
            finally
            {
                if (sv != null) info.Restore(sv, s, refs);
                else { *(int*)(s + info.BusySlot) = 0; Array.Clear(refs, info.RefBase, info.RefSize); } // (do not keep the objects alive)
            }
        }
    }

    /// <summary>An iterator (yield): MoveNext is a Step.</summary>
    internal abstract unsafe class ScriptIter : ScriptCo, IEnumerator, IEnumerable, IDisposable
    {
        bool _handed; // GetEnumerator gave this one out
        byte[]? _v0; object?[]? _r0; // the region as the call left it: GetEnumerator of an IEnumerable starts from it again

        /// <summary>MkIter: a new iterator of info's function, the region as the call left it.</summary>
        public static ScriptIter Make(LambdaInfo info, int* code, byte* s, object?[] refs, object?[] pool, int itSlot)
        {
            var it = (ScriptIter)New(info, code, s, refs, pool, itSlot);
            it.Snapshot();
            if (info.IterEnumerable) { it._v0 = (byte[])it.V.Clone(); it._r0 = (object?[])it.R.Clone(); }
            return it;
        }

        /// <summary>IterYield: the value at slot is the current one; the body goes on at resume.</summary>
        public abstract void Yield(byte* s, object?[] refs, int slot, int resume);

        public bool MoveNext()
        {
            if (State < 0) return false;
            Step();
            return State >= 0;
        }

        public void Reset() => throw new NotSupportedException();
        public void Dispose() { State = -1; V = Array.Empty<byte>(); R = Array.Empty<object?>(); }
        public abstract object? CurrentObject { get; }
        object? IEnumerator.Current => CurrentObject;

        /// <summary>IEnumerable: this one the first time (not started), else a new iterator from the call's region (as C#'s).</summary>
        protected ScriptIter Fresh()
        {
            if (_v0 == null) return this; // (an IEnumerator: not enumerable again)
            if (!_handed && State == Info.IterEntry) { _handed = true; return this; }
            var it = (ScriptIter)MemberwiseClone();
            it._handed = true; it.State = Info.IterEntry;
            it.V = (byte[])_v0.Clone(); it.R = (object?[])_r0!.Clone();
            return it;
        }

        IEnumerator IEnumerable.GetEnumerator() => Fresh();
    }

    /// <summary>The iterator of a function returning IEnumerator&lt;T&gt; / IEnumerable&lt;T&gt; (T object: the non-generic ones).</summary>
    internal sealed unsafe class ScriptIter<T> : ScriptIter, IEnumerator<T>, IEnumerable<T>
    {
        T _cur = default!;
        public T Current => _cur;
        public override object? CurrentObject => _cur;

        public override void Yield(byte* s, object?[] refs, int slot, int resume)
        {
            _cur = Info.IterRef ? (T)refs[slot]! : Unsafe.Read<T>(s + slot);
            Resume(resume);
        }

        public IEnumerator<T> GetEnumerator() => (ScriptIter<T>)Fresh();
    }

    /// <summary>
    /// An async function's state (await). The call runs the body until it stops at an await of something not completed;
    /// that registered Go with the awaiter (awaiter.OnCompleted, compiled as script code: any awaitable). Go runs it on from
    /// there, on whatever thread the awaiter calls it (Unity: the main thread). A Go that comes while the body still runs (the
    /// awaiter completed at once, or another thread) runs it again after it stopped. The Task completes once the body is out
    /// of the frame (its continuations may run the script again).
    /// </summary>
    internal abstract unsafe class ScriptAsync : ScriptCo, IAsyncStateMachine
    {
        public Action Go = null!;
        bool _running, _again;
        protected Exception? Failed;
        protected bool Done;
        // a return type with an AsyncMethodBuilder (ValueTask, UniTask, Awaitable, ...): the builder (boxed: its methods are
        // called on the box, which keeps what they change), and the await that stopped (passed to it after the step)
        protected object? Builder;
        AwaitSite? _pending; int _pendingSlot;

        void IAsyncStateMachine.MoveNext() => Run();
        void IAsyncStateMachine.SetStateMachine(IAsyncStateMachine stateMachine) { }

        /// <summary>AsyncAwaitB: stopped at an await of the awaiter at slot; the builder is told after the step (AwaitUnsafeOnCompleted).</summary>
        public void AwaitB(int slot, AwaitSite site, int resume) { Resume(resume); _pending = site; _pendingSlot = slot; }

        /// <summary>The awaiter at slot, from the region copied out (a reference slot: as it is, else boxed from its bytes).</summary>
        object AwaiterOf(AwaitSite site, int slot)
        {
            if (site.IsRef) return R[slot - Info.RefBase]!;
            var box = Activator.CreateInstance(site.Type)!;
            fixed (byte* v = V) Unsafe.CopyBlockUnaligned(ref Boxes.Payload(box), ref v[slot - Info.ValBase], (uint)site.Size);
            return box;
        }

        static Exception Unwrap(Exception e) => e is System.Reflection.TargetInvocationException { InnerException: { } i } ? i : e;

        /// <summary>MkAsync: the result of the call into dst (a reference slot, or a struct's bytes: ValueTask, UniTask).</summary>
        public void WriteTask(byte* s, object?[] refs, int dst)
        {
            if (dst < 0) return;
            if (Info.AsyncBuilder is AsyncBuilder ab)
            {
                var task = ab.TaskGet.Invoke(Builder, null);
                if (ab.RetRef) refs[dst] = task;
                else Unsafe.CopyBlockUnaligned(ref *(s + dst), ref Boxes.Payload(task!), (uint)ab.RetSize);
            }
            else refs[dst] = Info.AsyncValueTask ? ValueTaskBox() : Task;
        }

        /// <summary>The ValueTask (ValueTask&lt;T&gt;) of the call: the value when the body ended at once, else over the Task.</summary>
        protected abstract object ValueTaskBox();

        /// <summary>MkAsync: the state, $cont (the slot the awaits pass to OnCompleted) holding Go; runs the body to its first stop.</summary>
        public static ScriptAsync Start(LambdaInfo info, int* code, byte* s, object?[] refs, object?[] pool, int itSlot, int contSlot)
        {
            var a = (ScriptAsync)New(info, code, s, refs, pool, itSlot);
            a.Init(info.AsyncVoid || info.AsyncBuilder != null);
            a.Go = a.Run;
            refs[contSlot] = a.Go;
            a.First = true;
            if (info.AsyncBuilder is AsyncBuilder ab)
            {
                // as C#: Create, then Start (it calls MoveNext: the body to its first stop)
                a.Builder = ab.Create.Invoke(null, null);
                try { ab.Start.Invoke(a.Builder, new object?[] { a }); }
                catch (System.Reflection.TargetInvocationException e) when (e.InnerException != null) { System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(e.InnerException).Throw(); }
            }
            else a.Run();
            return a;
        }

        public abstract object? Task { get; }
        protected abstract void Init(bool isVoid);

        public void Await(int resume) => Resume(resume);

        /// <summary>AsyncDone: the result (slot -1: none); the body ends after it.</summary>
        public abstract void SetResult(byte* s, object?[] refs, int slot);

        void Run()
        {
            lock (this) { if (_running) { _again = true; return; } _running = true; }
            for (;;)
            {
                try { Step(); }
                catch (Exception e) { Failed = e; State = -1; }
                if (State >= 0 && _pending is AwaitSite site)
                {
                    // the builder arranges the continuation (it may call MoveNext at once: _again)
                    _pending = null;
                    try { site.OnCompleted.Invoke(Builder, new object?[] { AwaiterOf(site, _pendingSlot), this }); }
                    catch (Exception e) { Failed = Unwrap(e); State = -1; }
                }
                lock (this)
                {
                    if (_again && State >= 0) { _again = false; continue; }
                    _running = false;
                }
                break;
            }
            if (State < 0) Complete();
        }

        protected abstract void Complete();
    }

    internal sealed unsafe class ScriptAsync<T> : ScriptAsync
    {
        // made when the Task is asked for before the body ended (it completed at once: a completed Task, no source)
        TaskCompletionSource<T>? _tcs;
        T _result = default!;
        bool _isVoid, _completed; // async void (an exception goes to the caller of the step it happened in); the body ended

        public override object? Task
        {
            get
            {
                lock (this)
                {
                    if (_completed)
                    {
                        if (Failed is OperationCanceledException oce) return System.Threading.Tasks.Task.FromCanceled<T>(oce.CancellationToken);
                        if (Failed != null) return System.Threading.Tasks.Task.FromException<T>(Failed);
                        return Info.AsyncNoResult ? System.Threading.Tasks.Task.CompletedTask : System.Threading.Tasks.Task.FromResult(_result);
                    }
                    return (_tcs ??= new TaskCompletionSource<T>()).Task;
                }
            }
        }

        protected override void Init(bool isVoid) => _isVoid = isVoid;

        protected override object ValueTaskBox()
        {
            lock (this)
                if (_completed && Failed == null)
                    return Info.AsyncNoResult ? (object)default(ValueTask) : new ValueTask<T>(_result);
            var t = Task!;
            return Info.AsyncNoResult ? (object)new ValueTask((Task)t) : new ValueTask<T>((Task<T>)t);
        }

        public override void SetResult(byte* s, object?[] refs, int slot)
        {
            if (slot >= 0) _result = Info.IterRef ? (T)refs[slot]! : Unsafe.Read<T>(s + slot);
            Done = true;
        }

        protected override void Complete()
        {
            var e = Failed;
            if (Info.AsyncBuilder is AsyncBuilder ab)
            {
                if (e != null) ab.SetException.Invoke(Builder, new object?[] { e });
                else ab.SetResult.Invoke(Builder, ab.SetResult.GetParameters().Length == 0 ? null : new object?[] { _result });
                return;
            }
            if (_isVoid) { if (e != null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(e).Throw(); return; }
            lock (this) { _completed = true; if (_tcs == null) return; } // (asked for later: a completed Task)
            if (e is OperationCanceledException oce) _tcs.TrySetCanceled(oce.CancellationToken);
            else if (e != null) _tcs.TrySetException(e);
            else _tcs.TrySetResult(_result);
        }
    }

    /// <summary>The AsyncMethodBuilder of an async function's return type (CompilerAsync): its methods, closed for the state.</summary>
    internal sealed class AsyncBuilder
    {
        public System.Reflection.MethodInfo Create = null!, Start = null!, TaskGet = null!, SetResult = null!, SetException = null!;
        public bool RetRef; public int RetSize; // the return type: a reference slot, else a struct of RetSize bytes
    }

    /// <summary>An await in a function with a builder: the builder's AwaitUnsafeOnCompleted / AwaitOnCompleted for its awaiter.</summary>
    internal sealed class AwaitSite
    {
        public System.Reflection.MethodInfo OnCompleted = null!;
        public Type Type = null!; public bool IsRef; public int Size;
    }
}
#endif
