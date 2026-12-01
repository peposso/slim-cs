using System;
using System.Collections;
using System.Collections.Generic;
using System.Runtime.CompilerServices;

namespace SlimCs
{
    /// <summary>
    /// An iterator of a script function with `yield` (Compiler.Iterators). The function's region of the frame (its parameters
    /// and locals) is the iterator's state: copied out when it stops (yield), copied back in to go on. What the region held
    /// before (another call of the function running, another iterator of it) is put back after, as a recursive call's is
    /// (LambdaInfo.Save / Restore): iterators of one function can run nested (a recursive tree walk) or interleaved.
    /// The body runs in a VM loop of its own (MoveNext from the host, or from the script's foreach: an interface call).
    /// </summary>
    [Unity.IL2CPP.CompilerServices.Il2CppSetOption(Unity.IL2CPP.CompilerServices.Option.NullChecks, false)]
    [Unity.IL2CPP.CompilerServices.Il2CppSetOption(Unity.IL2CPP.CompilerServices.Option.ArrayBoundsChecks, false)]
    internal abstract unsafe class ScriptIter : IEnumerator, IEnumerable, IDisposable
    {
        protected LambdaInfo Info = null!;
        int* _code; byte* _s; object?[] _refs = null!; object?[] _pool = null!; // the frame (Refs keeps it alive)
        int _itSlot;
        int _state; // the code offset to go on from; -1: done
        bool _handed; // GetEnumerator gave this one out
        byte[] _v = null!; object?[] _r = null!; // the region while stopped
        byte[]? _v0; object?[]? _r0; // the region as the call left it: GetEnumerator of an IEnumerable starts from it again

        /// <summary>MkIter: a new iterator of info's function, the region as the call left it.</summary>
        public static ScriptIter Make(LambdaInfo info, int* code, byte* s, object?[] refs, object?[] pool, int itSlot)
        {
            var it = (ScriptIter)Activator.CreateInstance(info.IterType!)!;
            it.Info = info; it._code = code; it._s = s; it._refs = refs; it._pool = pool; it._itSlot = itSlot;
            it._state = info.IterEntry;
            it._v = new byte[info.ValSize]; it._r = new object?[info.RefSize];
            fixed (byte* v = it._v) Unsafe.CopyBlockUnaligned(v, s + info.ValBase, (uint)info.ValSize);
            Array.Copy(refs, info.RefBase, it._r, 0, info.RefSize);
            if (info.IterEnumerable) { it._v0 = (byte[])it._v.Clone(); it._r0 = (object?[])it._r.Clone(); }
            return it;
        }

        /// <summary>IterYield: the value at slot is the current one; the body goes on at resume.</summary>
        public abstract void Yield(byte* s, object?[] refs, int slot, int resume);
        public void End() => _state = -1;
        protected void Resume(int resume) => _state = resume;

        public bool MoveNext()
        {
            if (_state < 0) return false;
            var info = Info;
            if (info.Disposed) ScriptProgram.ThrowDisposed();
            byte* s = _s; var refs = _refs;
            // what the region holds now (a running call of the function) is put back after. Not running and no Envs (closures
            // of its last call read the region): nobody needs it, no copy (other iterators keep their own)
            var sv = *(int*)(s + info.BusySlot) != 0 || info.EnvSlots != null ? info.Save(s, refs, info.ValSize, info.RefSize, true) : null;
            try
            {
                fixed (byte* v = _v) Unsafe.CopyBlockUnaligned(s + info.ValBase, v, (uint)info.ValSize);
                Array.Copy(_r, 0, refs, info.RefBase, info.RefSize);
                refs[_itSlot] = this;
                *(int*)(s + info.BusySlot) = 1; // running: a call of the function from its body saves the region (recursion)
                var f = Unsafe.As<Frame>(refs[refs.Length - 1]!);
                int height = f.StackOffset;
                int at = _state;
                _state = -1; // (an exception ends it; IterYield sets where to go on)
                f.PushHost();
                try { if (info.Eh == null) Vm.Exec(_code, s, refs, _pool, at); else Vm.ExecEh(_code, s, refs, _pool, at, info.Eh); }
                catch { f.DisposeLoops(*(int*)(s - 24), height + 2, info.Entry, _pool); f.Unwind(height); throw; }
                if (_state >= 0)
                {
                    refs[_itSlot] = null;
                    fixed (byte* v = _v) Unsafe.CopyBlockUnaligned(v, s + info.ValBase, (uint)info.ValSize);
                    Array.Copy(refs, info.RefBase, _r, 0, info.RefSize);
                }
                else { _v = Array.Empty<byte>(); _r = Array.Empty<object?>(); } // done: the state goes
            }
            finally
            {
                if (sv != null) info.Restore(sv, s, refs);
                else { *(int*)(s + info.BusySlot) = 0; Array.Clear(refs, info.RefBase, info.RefSize); } // (do not keep the objects alive)
            }
            return _state >= 0;
        }

        public void Reset() => throw new NotSupportedException();
        public void Dispose() { _state = -1; _v = Array.Empty<byte>(); _r = Array.Empty<object?>(); }
        public abstract object? CurrentObject { get; }
        object? IEnumerator.Current => CurrentObject;

        /// <summary>IEnumerable: this one the first time (not started), else a new iterator from the call's region (as C#'s).</summary>
        protected ScriptIter Fresh()
        {
            if (_v0 == null) return this; // (an IEnumerator: not enumerable again)
            if (!_handed && _state == Info.IterEntry) { _handed = true; return this; }
            var it = (ScriptIter)MemberwiseClone();
            it._handed = true; it._state = Info.IterEntry;
            it._v = (byte[])_v0.Clone(); it._r = (object?[])_r0!.Clone();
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
}
