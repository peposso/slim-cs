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

        /// <summary>A new one of info's function, the region as the call left it (made by MkIter / MkAsync).</summary>
        protected static ScriptCo New(LambdaInfo info, int* code, byte* s, object?[] refs, object?[] pool, int itSlot)
        {
            var it = (ScriptCo)Activator.CreateInstance(info.IterType!)!;
            it.Info = info; it._code = code; it._s = s; it._refs = refs; it._pool = pool; it.ItSlot = itSlot;
            it.State = info.IterEntry;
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
        protected void Step()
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
    internal abstract unsafe class ScriptAsync : ScriptCo
    {
        public Action Go = null!;
        bool _running, _again;
        protected Exception? Failed;
        protected bool Done;

        /// <summary>MkAsync: the state, $cont (the slot the awaits pass to OnCompleted) holding Go; runs the body to its first stop.</summary>
        public static ScriptAsync Start(LambdaInfo info, int* code, byte* s, object?[] refs, object?[] pool, int itSlot, int contSlot)
        {
            var a = (ScriptAsync)New(info, code, s, refs, pool, itSlot);
            a.Init(info.AsyncVoid);
            a.Go = a.Run;
            refs[contSlot] = a.Go;
            a.Snapshot();
            a.Run();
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
        // null: async void (an exception goes to the caller of the step it happened in)
        TaskCompletionSource<T>? _tcs;
        T _result = default!;

        public override object? Task => _tcs?.Task;

        protected override void Init(bool isVoid) { if (!isVoid) _tcs = new TaskCompletionSource<T>(); }

        public override void SetResult(byte* s, object?[] refs, int slot)
        {
            if (slot >= 0) _result = Info.IterRef ? (T)refs[slot]! : Unsafe.Read<T>(s + slot);
            Done = true;
        }

        protected override void Complete()
        {
            var e = Failed;
            if (_tcs == null) { if (e != null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(e).Throw(); return; }
            if (e is OperationCanceledException oce) _tcs.TrySetCanceled(oce.CancellationToken);
            else if (e != null) _tcs.TrySetException(e);
            else _tcs.TrySetResult(_result);
        }
    }
}
