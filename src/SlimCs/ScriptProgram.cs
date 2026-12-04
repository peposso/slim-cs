#if !SLIMCS // the runtime: not read by SlimCs itself (a script compiler uses the host's)
using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace SlimCs
{
    /// <summary>
    /// Native blocks the GC does not see (a frame, a program's code): large ones are told to it (GC.AddMemoryPressure), so
    /// programs and frames dropped by the host are collected before their native memory piles up. Small ones are not (the
    /// call costs more than it is worth for them: a frame is made per run of a script with closures).
    /// IL2CPP: AddMemoryPressure does nothing there (libil2cpp's GarbageCollector::AddMemoryPressure is empty), and that is
    /// fine: its GC (Boehm) has no generations, so every collection sees every dropped frame / program and queues its
    /// finalizer, and Unity collects often (a small heap, allocations every frame). It is CoreCLR (and Mono in the editor)
    /// where a frame promoted to gen 2 could wait long for a full collection: the pressure is for them.
    ///
    /// Native memory is freed by the finalizers, or at once by ScriptProgram.Dispose. Delegates of a script (lambdas, closures,
    /// script methods) point into the frame (S) and the code and keep the frame alive through Refs (its last element is the
    /// frame), so a finalizer runs only when none of them is left. After Dispose they may still be called: each one checks
    /// its LambdaInfo.Disposed first and throws (one load and a branch per call from the host), so nothing reads the freed memory.
    /// </summary>
    internal static class NativeSize
    {
        const long Min = 16 * 1024;
        public static long Add(long bytes) { if (bytes < Min) return 0; GC.AddMemoryPressure(bytes); return bytes; }
        public static void Remove(long bytes) { if (bytes > 0) GC.RemoveMemoryPressure(bytes); }
    }

    /// <summary>Value slots live in unmanaged memory so the hot path needs no pinning.</summary>
    internal sealed unsafe class Frame
    {
        public readonly byte* S;
        public readonly object?[] Refs;
        readonly ScriptProgram _owner; // a frame (via its last refs slot) keeps its program's code alive for lambdas

        // The call stack of lambdas that run inside the VM loop: int pairs (return offset, tag), see gen_vm.py (CallGo / RetF).
        // Its top pointer lives in the header below S, where the loop reads it as *(int**)(s - 8).
        // Header (32 bytes): s - 8 call stack top, s - 12 recursion depth, s - 16 loop steps left, s - 24 code offset of an error (-1: none).
        public const int Header = 32;
        int* _stack;
        int _stackInts;
        readonly int _headroom; // ints always free after a checked push: fast calls push without checking (at most one per lambda)

        public Frame(ScriptProgram owner, int vals, int refs, long[] constInit, int lambdas)
        {
            _owner = owner;
            byte* block = (byte*)Marshal.AllocHGlobal(vals + Header); // vals: frame size in bytes
            _pressure = NativeSize.Add(vals + Header);
            S = block + Header;
            new Span<byte>(block, vals + Header).Clear();
            *(int*)(S - 24) = -1;
            constInit.AsSpan().CopyTo(new Span<long>(S, constInit.Length));
            Refs = new object?[refs + 1];
            Refs[refs] = this; // lambda delegates hold Refs: this keeps S (and the program) alive as long as they live
            _headroom = 2 * (lambdas + 2);
            _stackInts = _headroom + 64;
            _stack = (int*)Marshal.AllocHGlobal(_stackInts * sizeof(int));
            Top = _stack;
        }

        readonly long _pressure;

        // the frame's native memory: freed here, or by ScriptProgram.Dispose (see NativeSize)
        ~Frame() => FreeNative();

        bool _freed;

        /// <summary>ScriptProgram.Dispose: the native blocks now (the program refuses runs and delegate calls after it).</summary>
        internal void Free() { FreeNative(); GC.SuppressFinalize(this); }

        void FreeNative()
        {
            if (_freed) return;
            _freed = true;
            NativeSize.Remove(_pressure);
            Marshal.FreeHGlobal((IntPtr)(S - Header));
            Marshal.FreeHGlobal((IntPtr)_stack);
        }

        int* Top
        {
            [MethodImpl(MethodImplOptions.AggressiveInlining)] get => *(int**)(S - 8);
            [MethodImpl(MethodImplOptions.AggressiveInlining)] set => *(int**)(S - 8) = value;
        }

        /// <summary>Height of the call stack (for <see cref="Unwind"/>).</summary>
        public int StackOffset => (int)(Top - _stack);
        public ScriptProgram Program => _owner;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        void PushRaw(int ret, int tag)
        {
            int** top = (int**)(S - 8); // Top, read in place (the property stayed a call on IL2CPP)
            int* t = *top;
            if (t + 2 + _headroom > _stack + _stackInts) t = GrowStack(t);
            t[0] = ret; t[1] = tag;
            *top = t + 2;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        int* GrowStack(int* t)
        {
            int used = (int)(t - _stack);
            _stackInts = _stackInts * 2 + _headroom;
            _stack = (int*)Marshal.ReAllocHGlobal((IntPtr)_stack, (IntPtr)(_stackInts * sizeof(int)));
            return _stack + used;
        }

        // calls that have more to do on return than a fast call: recursive ones, and calls made by CallL / CallF
        public CallRec[] Calls = Array.Empty<CallRec>(); // allocated on the first slow call (most frames never make one: docs/PERF_NOTES.md (GC P0-1))
        public int Depth;

        public void PushSlow(LambdaInfo info, int ret, int kind, int dst, LamSaved? sv)
        {
            if (Depth == Calls.Length) Array.Resize(ref Calls, Depth == 0 ? 8 : Depth * 2);
            ref var c = ref Calls[Depth++];
            // stored only when they change (a recursion at the same depth finds the same ones): no GC write barrier
            if (!ReferenceEquals(c.Info, info)) c.Info = info;
            if (!ReferenceEquals(c.Sv, sv)) c.Sv = sv;
            c.Kind = kind; c.Dst = dst;
            PushRaw(ret, Depth);
        }

        /// <summary>The lambda is invoked from outside the VM loop: its RetF leaves the loop.</summary>
        public void PushHost() => PushRaw(0, 0);

        /// <summary>An exception left the VM: drops the calls above the given height and marks their lambdas as not running.</summary>
        /// <summary>Entry offset of the function the newest call record runs (fast record: found by its busy slot).</summary>
        public int TopEntry(object?[] pool)
        {
            int tag = Top[-1];
            if (tag > 0) return Calls[tag - 1].Info.Entry;
            foreach (var o in pool) if (o is LambdaInfo li && li.BusySlot == -tag) return li.Entry;
            return -1;
        }

        /// <summary>Drops the newest call record (as Unwind does) and returns its return offset.</summary>
        public int PopOne()
        {
            int ret = Top[-2];
            Unwind(StackOffset - 2);
            return ret;
        }

        /// <summary>
        /// An exception leaves the calls above `height` and then the code of finalOwner: disposes the enumerators of the foreach
        /// loops it leaves (ip: where it was thrown, in the newest call). Before Unwind (the call records are read).
        /// </summary>
        public void DisposeLoops(int ip, int height, int finalOwner, object?[] pool)
        {
            var p = _owner;
            if (p.Loops == null || ip < 0) return;
            int* t = Top, to = _stack + height;
            while (t > to)
            {
                t -= 2;
                int tag = t[1], owner = -1;
                if (tag > 0) owner = Calls[tag - 1].Info.Entry;
                else if (tag < 0) { foreach (var o in pool) if (o is LambdaInfo li && li.BusySlot == -tag) { owner = li.Entry; break; } }
                else return; // a host call's record: its own catch (RunNested) has done the code above it
                if (owner > 0) LoopCleanup.Run(p, Refs, pool, owner, ip, -1);
                ip = t[0] - 1; // inside the caller's call instruction
            }
            LoopCleanup.Run(p, Refs, pool, finalOwner, ip, -1);
        }

        public void Unwind(int offset)
        {
            int* t = Top, to = _stack + offset;
            while (t > to)
            {
                t -= 2;
                int tag = t[1];
                if (tag < 0) *(int*)(S - tag) = 0;
                else if (tag > 0)
                {
                    ref var c = ref Calls[tag - 1];
                    Depth = tag - 1;
                    if (c.Sv != null) c.Info.Restore(c.Sv, S, Refs); else *(int*)(S + c.Info.BusySlot) = 0;
                    c.Info = null!; c.Sv = null;
                }
            }
            Top = t;
        }
    }

    /// <summary>Where a script keeps a value of the host. Kind: 0 ref slot, -1 up to 8 bytes (Bits), else the bytes of a boxed struct.</summary>
    internal struct GlobalSlot { public Global G; public int Slot, Kind; }

    /// <summary>
    /// A foreach loop whose enumerator is disposed when an exception leaves it (the loop itself has no try: see LoopCleanup).
    /// Owner: entry of the code body it is in (0: the top level); [Start, End): its code; Slot: the enumerator's ref slot;
    /// Adapter: pool index of its EnumAdapter (-1: IDisposable); Guard: the type the slot holds while the loop runs.
    /// </summary>
    internal struct EnumLoop { public int Owner, Start, End, Slot, Adapter; public Type Guard; }

    /// <summary>Code [Start, End) of the lambda (or function) whose entry is Entry: its body and its host copy.</summary>
    internal struct LamRange { public int Entry, Start, End; }

    /// <summary>Enumerators of the foreach loops an exception leaves (only on the exception paths: no cost on the normal ones).</summary>
    internal static class LoopCleanup
    {
        static int OwnerOf(LamRange[] r, int ip)
        {
            int owner = 0, start = -1;
            foreach (var x in r) if (ip >= x.Start && ip < x.End && x.Start > start) { owner = x.Entry; start = x.Start; }
            return owner;
        }

        /// <summary>
        /// Disposes the enumerators of owner's loops around ip (not those around keep: a handler inside them catches).
        /// An ip inside a lambda written in owner's code (one invoked through the host, which leaves no call record) counts
        /// as where the lambda is written.
        /// </summary>
        public static void Run(ScriptProgram p, object?[] refs, object?[] pool, int owner, int ip, int keep)
        {
            var loops = p.Loops!;
            if (p.LamRanges != null)
                for (int k = 0; ; k++)
                {
                    int o = OwnerOf(p.LamRanges, ip);
                    if (o == owner) break;
                    if (o == 0 || k > 64) return; // not in owner's code
                    ip = o - 1; // the Jmp over the lambda
                }
            foreach (var l in loops)
            {
                if (l.Owner != owner || ip < l.Start || ip >= l.End || keep >= l.Start && keep < l.End) continue;
                var e = refs[l.Slot];
                if (e == null || !l.Guard.IsInstanceOfType(e)) continue;
                refs[l.Slot] = null;
                try { if (l.Adapter >= 0) ((EnumAdapter)pool[l.Adapter]!).End(e); else (e as IDisposable)?.Dispose(); }
                catch (Exception) { } // the exception that left the loop is the one reported
            }
        }
    }

    /// <summary>What a call has to do on return besides continuing (see Frame.PushSlow).</summary>
    internal struct CallRec
    {
        public LambdaInfo Info;
        public int Kind, Dst;    // where the result goes (CallL kind code; 0: no result)
        public LamSaved? Sv;     // the lambda's frame region when the call was recursive
    }

    /// <summary>Compiled script: bytecode + constants + frame layout.</summary>
    [Unity.IL2CPP.CompilerServices.Il2CppSetOption(Unity.IL2CPP.CompilerServices.Option.NullChecks, false)]
    [Unity.IL2CPP.CompilerServices.Il2CppSetOption(Unity.IL2CPP.CompilerServices.Option.ArrayBoundsChecks, false)]
    public sealed unsafe class ScriptProgram : IDisposable
    {
        readonly int _codeLen;
        internal readonly int* _codePtr; // the bytecode in unmanaged memory (no pinning per call; no managed copy is kept)
        internal readonly object?[] _pool;
        readonly int _valCount, _refCount, _lambdas;
        internal readonly int[] _params;
        readonly long[] _constInit;
        Frame? _frame;
        bool _busy;
#if DEBUG
        int _owner; // the thread holding _frame (Debug: concurrent runs are reported)
#endif

        internal GlobalSlot[]? Globals; // the host's values to copy in when a run starts
        internal ScriptType[] Types = System.Array.Empty<ScriptType>(); // the script's classes

        /// <summary>
        /// A new object of script class className (it lists a host base with a relay) on a relay the host made itself
        /// (a MonoBehaviour from AddComponent): its constructor runs with args, and its relay is that object (no factory
        /// call). The host keeps the result (and gives it to the relay: <see cref="IScriptRelay.Script"/>). Run the program first
        /// (that registers the class's methods).
        /// </summary>
        public ScriptObject Attach(string className, object relay, params object?[] args)
        {
            ThrowIfDisposed();
            ScriptType? st = null;
            foreach (var t in Types) if (t.Name == className) st = t;
            if (st == null) throw new SlimCsException($"クラス '{className}' はありません", -1);
            bool fits = false;
            foreach (var (h, _) in st.AllRelays()) if (h.IsInstanceOfType(relay)) fits = true;
            if (!fits)
                throw new SlimCsException($"{className} の中継は {relay.GetType().Name} ではありません", -1);
            Delegate? ctor = null; // the first one taking that many arguments
            foreach (int i in st.CtorIndexes) if (st.Methods[i] is Delegate d && d.GetType().GetMethod("Invoke")!.GetParameters().Length == args.Length + 1) { ctor = d; break; }
            if (ctor == null) throw new SlimCsException($"{className} に引数 {args.Length} 個のコンストラクタがありません (プログラムを先に実行します)", -1);
            var o = st.Alloc();
            ScriptRelays.Pending = relay; ScriptRelays.PendingFor = o;
            try
            {
                if (ctor is Action<ScriptObject> a0) a0(o);
                else { var all = new object?[args.Length + 1]; all[0] = o; Array.Copy(args, 0, all, 1, args.Length); ctor.DynamicInvoke(all); }
            }
            catch (System.Reflection.TargetInvocationException e) when (e.InnerException != null) { System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(e.InnerException).Throw(); }
            finally { ScriptRelays.Pending = null; ScriptRelays.PendingFor = null; }
            return o;
        }

        /// <summary>A class the script declares (`class Enemy { ... }`). Its methods are registered when the program runs.</summary>
        public ScriptType Type(string name)
        {
            ThrowIfDisposed();
            foreach (var t in Types) if (t.Name == name) return t;
            throw new SlimCsException($"クラス '{name}' はありません", -1);
        }

        internal bool FreshFrames; // a lambda captures a variable: every run gets its own frame (delegates keep it alive)
        internal SourceMap Map = null!; // where the source lines start: errors are reported as source, line and column
        internal int[] PosMap = Array.Empty<int>(); // pairs (end code offset, source position): where an error at a code offset is reported

        int SourcePos(int ip)
        {
            for (int i = 0; i + 1 < PosMap.Length; i += 2) if (PosMap[i] > ip) return PosMap[i + 1];
            return 0;
        }
        internal bool Prep; // Globals != null || MaxSteps > 0 (one test per run)
        internal int MaxSteps; // > 0: loops count their iterations down from this in the frame header (the Step instruction)
        internal SlimScript? Engine; // null: compiled by the static entry points
        internal bool Raw; // exceptions of the host leave as they are (the static entry points: hosts catch them by type)
        internal int Nul; // Nullable<T> (kept in a ref slot) by position: bit i = parameter i, bit 31 = result (see SlotOf.Hot)
        internal EhEntry[]? Eh; // exception table; null when the script has no try (plain, faster VM loop)
        internal EnumLoop[]? Loops; // foreach loops with an enumerator to dispose when an exception leaves them (null: none)
        internal LamRange[]? LamRanges;
        internal int[] Code => new Span<int>(_codePtr, _codeLen).ToArray(); // a copy (Disassemble, tools)
        internal int ValCount => _valCount;
        internal long[] ConstInit => _constInit;
        internal int[] ParamSlots => _params;

        /// <summary>Static type of the result (typeof(void) when the script produces none).</summary>
        public Type ResultType { get; }

        /// <summary>code: its first codeLen ints (the compiler's list's own array: no copy before this one).</summary>
        internal ScriptProgram(int[] code, int codeLen, object?[] pool, int valCount, int refCount, Type resultType, int[] paramSlots, long[] constInit)
        {
            _constInit = constInit;
            _codeLen = codeLen;
            _codePtr = (int*)Marshal.AllocHGlobal(codeLen * sizeof(int));
            _pressure = NativeSize.Add((long)codeLen * sizeof(int));
            code.AsSpan(0, codeLen).CopyTo(new Span<int>(_codePtr, codeLen));
            _pool = pool;
            foreach (var o in pool) if (o is LambdaInfo) _lambdas++;
            _valCount = valCount;
            _refCount = refCount;
            ResultType = resultType;
            _params = paramSlots;
        }

        // One frame per program. Re-entrant calls (script -> C# -> same delegate) get a fresh frame.
        // Not safe for concurrent calls from multiple threads (speed over safety; compile one delegate per thread).
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal Frame Rent()
        {
            if (_busy || _frame == null) return RentSlow(); // FreshFrames: _frame stays null, so every run comes here
            _busy = true;
#if DEBUG
            _owner = Environment.CurrentManagedThreadId;
#endif
            return _frame;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        Frame RentSlow()
        {
            ThrowIfDisposed();
#if DEBUG
            // a run of another thread holds the frame: concurrent runs of one program share its frame state (not supported)
            if (_busy && _owner != Environment.CurrentManagedThreadId)
                throw new InvalidOperationException("同じスクリプトが別のスレッドで実行中です (ScriptProgram / コンパイルしたデリゲートはスレッドごとに作ります)");
#endif
            if (FreshFrames) return _lastFresh = new Frame(this, _valCount, _refCount, _constInit, _lambdas);
            if (_frame == null)
            {
                _frame = new Frame(this, _valCount, _refCount, _constInit, _lambdas); _busy = true;
#if DEBUG
                _owner = Environment.CurrentManagedThreadId;
#endif
                return _frame;
            }
            // a re-entrant run (script -> C# -> the same script): a frame from the spares, else a new one (docs/PERF_NOTES.md (GC P1-2))
            if (_nSpare > 0) { var sp = _spare![--_nSpare]!; _spare[_nSpare] = null; return sp; }
            return new Frame(this, _valCount, _refCount, _constInit, _lambdas);
        }

        // frames of re-entrant runs, kept for the next one (as _frame is: lambdas of a run that ended share their slots)
        Frame?[]? _spare;
        int _nSpare;
        const int MaxSpare = 16; // re-entrant depth kept without allocating (each spare holds its value block)

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal void Return(Frame f)
        {
            if (f == _frame) _busy = false;
            else if (!FreshFrames) ReturnSpare(f);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        void ReturnSpare(Frame f)
        {
            if (_nSpare == MaxSpare) return;
            (_spare ??= new Frame?[MaxSpare])[_nSpare++] = f;
        }

        readonly long _pressure;
        // the code: freed here, or by Dispose (see NativeSize)
        ~ScriptProgram() { NativeSize.Remove(_pressure); Marshal.FreeHGlobal((IntPtr)_codePtr); }

        bool _disposed;

        /// <summary>
        /// Frees the program's native memory now (its code, its frames) instead of when the GC finalizes it. After it, a run,
        /// Evaluate, Attach, Type, Disassemble and a call of any delegate the program made (a lambda, a closure, a script
        /// method) throw ObjectDisposedException. Not during a run of the program (InvalidOperationException).
        /// Frames of earlier runs that delegates still hold (a script with closures gets a frame per run) are left to their
        /// finalizers: the delegates refuse to run, so nothing reads them.
        /// </summary>
        public void Dispose()
        {
            if (_disposed) return;
            if (_busy) throw new InvalidOperationException("実行中のスクリプトは Dispose できません");
            _disposed = true;
            foreach (var o in _pool) if (o is LambdaInfo li) li.Disposed = true;
            foreach (var t in Types) foreach (var d in t.Methods) if (d?.Target is Lam l) l.Info.Disposed = true;
            _frame?.Free(); _frame = null;
            _lastFresh?.Free(); _lastFresh = null;
            if (_spare != null) for (int i = 0; i < _nSpare; i++) { _spare[i]!.Free(); _spare[i] = null; }
            _nSpare = 0;
            NativeSize.Remove(_pressure);
            Marshal.FreeHGlobal((IntPtr)_codePtr);
            GC.SuppressFinalize(this);
        }

        void ThrowIfDisposed() { if (_disposed) ThrowDisposed(); }
        [MethodImpl(MethodImplOptions.NoInlining)]
        internal static void ThrowDisposed() => throw new ObjectDisposedException(nameof(ScriptProgram), "Dispose したスクリプトです");

        void LoadGlobals(Frame f)
        {
            foreach (var g in Globals!)
            {
                if (g.Kind == 0) f.Refs[g.Slot] = g.G.Obj;
                else if (g.Kind < 0) *(long*)(f.S + g.Slot) = g.G.Bits;
                else if (g.G.Obj != null) Unsafe.CopyBlockUnaligned(ref *(f.S + g.Slot), ref Boxes.Payload(g.G.Obj), (uint)g.Kind);
            }
        }

        /// <summary>Runs the script (the result is dropped).</summary>
        public void Evaluate()
        {
            var f = Rent();
            Exec(f);
            Return(f);
        }

        /// <summary>
        /// Runs the script and returns the value of `return` or of the last expression statement as TReturn (object: any type).
        /// A result of another type is converted implicitly (int to double, ...), or InvalidCastException.
        /// </summary>
        public TReturn? Evaluate<TReturn>()
        {
            var f = Rent();
            Exec(f);
            if (typeof(TReturn) == ResultType) { var r = Get<TReturn>(f); Return(f); return r; }
            object? o = BoxResult(f);
            Return(f);
            if (o is TReturn same) return same;
            if (o == null) return default(TReturn) == null ? default : throw new InvalidCastException($"結果の null を {typeof(TReturn).Name} にできません");
            if (Compiler.ConvertResult(o, typeof(TReturn), out var c)) return (TReturn?)c;
            throw new InvalidCastException($"結果の {o.GetType().Name} を {typeof(TReturn).Name} にできません");
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        void Exec(Frame f)
        {
            if (Prep) Prepare(f);
            // The VM runs on raw pointers whose owners (this, f) free them in finalizers. Every caller reads `this` and `f`
            // after Exec (Get / BoxResult / Return), so both stay reachable for the whole call: no GC.KeepAlive needed
            // (on IL2CPP it cost two out-of-line calls + a class-init check per call).
            try { if (Eh == null) Vm.Exec(_codePtr, f.S, f.Refs, _pool); else Vm.ExecEh(_codePtr, f.S, f.Refs, _pool, 0, Eh); }
            catch (Exception e)
            {
                var report = Failed(f, e); // out of line: keeps the hot caller small
                if (report == null) throw;
                throw report;
            }
        }

        /// <summary>Values to copy in before a run (SetGlobal) and the loop step limit.</summary>
        [MethodImpl(MethodImplOptions.NoInlining)]
        internal void Prepare(Frame f)
        {
            if (Globals != null) LoadGlobals(f);
            if (MaxSteps > 0) *(int*)(f.S - 16) = MaxSteps;
        }

        /// <summary>An exception left the VM: resets the frame, and returns the exception to throw (null: rethrow e as it is).</summary>
        [MethodImpl(MethodImplOptions.NoInlining)]
        internal Exception? Failed(Frame f, Exception e)
        {
            int at = *(int*)(f.S - 24);
            *(int*)(f.S - 24) = -1;
            if (Loops != null) f.DisposeLoops(at, 0, 0, _pool);
            f.Unwind(0); Return(f);
            if (e is SlimCsException ce) return ce.Line != 0 ? null : Map.At(ce.Position, ce.Text, ce.InnerException);
            if (Raw) return null;
            while (e is System.Reflection.TargetInvocationException && e.InnerException != null) e = e.InnerException;
            return Map.At(at < 0 ? 0 : SourcePos(at), $"{e.GetType().Name}: {e.Message}", e);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        void Set<T>(Frame f, int slot, T value, int i)
        {
            if (Slot.IsRef<T>((Nul >> i & 1) != 0)) f.Refs[slot] = value;
            else
            {
                if (Unsafe.SizeOf<T>() < sizeof(int)) *(long*)(f.S + slot) = 0; // bool/char are read as int
                Unsafe.Write(f.S + slot, value);
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        T Get<T>(Frame f)
        {
            if (Slot.IsRef<T>(Nul < 0)) return (T)f.Refs[0]!;
            return Unsafe.Read<T>(f.S);
        }

        /// <summary>Runs the script and returns its (boxed) result, or null.</summary>
        public object? Run()
        {
            var f = Rent();
            Exec(f);
            object? r = BoxResult(f);
            Return(f);
            return r;
        }

        object? BoxResult(Frame f) => BoxAt(f, ResultType, 0, 0);

        // the value of type t at value slot v (bytes) / ref slot r
        static object? BoxAt(Frame f, Type t, int v, int r)
        {
            byte* p = f.S + v;
            if (t == typeof(int)) return *(int*)p;
            if (t == typeof(long)) return *(long*)p;
            if (t == typeof(float)) return *(float*)p;
            if (t == typeof(double)) return *(double*)p;
            if (t == typeof(bool)) return *(int*)p != 0;
            if (t == typeof(char)) return (char)*(int*)p;
            if (t == typeof(byte)) return (byte)*(int*)p;
            if (t == typeof(sbyte)) return (sbyte)*(int*)p;
            if (t == typeof(short)) return (short)*(int*)p;
            if (t == typeof(ushort)) return (ushort)*(int*)p;
            if (t == typeof(uint)) return *(uint*)p;
            if (t == typeof(ulong)) return *(ulong*)p;
            if (t == typeof(string)) return f.Refs[r];
            if (t == typeof(void)) return null;
            if (t.IsEnum) return Enum.GetUnderlyingType(t) == typeof(long) || Enum.GetUnderlyingType(t) == typeof(ulong) ? Enum.ToObject(t, *(long*)p) : Enum.ToObject(t, *(int*)p);
            if (t.IsValueType && !Compiler.IsBoxed(t)) return SlimBindings.Box(t, p);
            return f.Refs[r];
        }

        internal Dictionary<string, (Type Type, int Slot)> Names = new Dictionary<string, (Type, int)>(); // top-level variables and functions
        Frame? _lastFresh; // FreshFrames: the frame of the latest run (Evaluate(name) reads it)

        /// <summary>
        /// The value of a top-level variable or function (as a delegate) of the script, as the latest run left it
        /// (the script runs first if it has not run yet). Converted like <see cref="Evaluate{TReturn}()"/>.
        /// </summary>
        public T? Evaluate<T>(string name)
        {
            ThrowIfDisposed();
            if (!Names.TryGetValue(name, out var n)) throw new SlimCsException($"トップレベルの変数・関数 '{name}' はありません", -1);
            var f = FreshFrames ? _lastFresh : _frame;
            if (f == null) { Evaluate(); f = FreshFrames ? _lastFresh! : _frame!; }
            object? o = Compiler.IsRef(n.Type) ? f.Refs[n.Slot] : BoxAt(f, n.Type, n.Slot, 0);
            if (o is T same) return same;
            if (o == null) return default(T) == null ? default : throw new InvalidCastException($"'{name}' の null を {typeof(T).Name} にできません");
            if (Compiler.ConvertResult(o, typeof(T), out var c)) return (T?)c;
            throw new InvalidCastException($"'{name}' の {o.GetType().Name} を {typeof(T).Name} にできません");
        }

        /// <summary>The names of the script's top-level variables and functions.</summary>
        public IEnumerable<string> TopLevelNames => Names.Keys;

        // ---- delegate targets (instantiated per call-site type arguments; AOT safe) ----






        internal void Action()
        {
            var f = Rent();
            Exec(f);
            Return(f);
        }





        /// <summary>Human-readable bytecode listing (for debugging).</summary>
        public string Disassemble()
        {
            ThrowIfDisposed();
            var sb = new System.Text.StringBuilder();
            var _code = Code;
            for (int i = 0; i < _code.Length;)
            {
                int op = _code[i];
                sb.Append(i.ToString().PadLeft(4)).Append(": ").Append(op == Op.Ext ? Op.ExtNames[_code[i + 1]] : Op.Names[op]);
                if (op == Op.Ext)
                {
                    int n = Op.ExtArity[_code[i + 1]];
                    for (int k = 2; k <= n + 1; k++) sb.Append(' ').Append(_code[i + k]);
                    sb.AppendLine();
                    i += n + 2;
                    continue;
                }
                int len = Op.Arity[op] + (op == Op.CallW ? _code[i + 3] : op == Op.CallR || op == Op.CallD ? _code[i + 2] : op == Op.CallL ? 2 * _code[i + 5] : op == Op.CallF ? 2 * _code[i + 4] + 2 : 0);
                for (int k = 1; k <= len; k++) sb.Append(' ').Append(_code[i + k]);
                sb.AppendLine();
                i += len + 1;
            }
            return sb.ToString();
        }
    }
}
#endif
