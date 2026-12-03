#if !SLIMCS // the runtime: not read by SlimCs itself (a script compiler uses the host's)
using System;
using System.Reflection;
using System.Runtime.CompilerServices;

namespace SlimCs
{
    /// <summary>
    /// A compiled lambda: its code lives inside the enclosing program's code (from <see cref="Entry"/> to a Ret) and it
    /// runs on the enclosing frame, so captured locals are plain slots; a delegate that may outlive its scope instance is
    /// bound to that instance's Envs (CompilerClosures).
    /// Its parameters / locals / temps sit in a frame region no outer code uses.
    /// </summary>
    [Unity.IL2CPP.CompilerServices.Il2CppSetOption(Unity.IL2CPP.CompilerServices.Option.NullChecks, false)]
    [Unity.IL2CPP.CompilerServices.Il2CppSetOption(Unity.IL2CPP.CompilerServices.Option.ArrayBoundsChecks, false)]
    internal sealed class LambdaInfo
    {
        public bool Disposed; // its program was disposed: delegates of it refuse to run (Lam)
        // an iterator function (yield): where its body starts (MoveNext's first run), the iterator class, whether its element
        // is a reference slot (Compiler.Iterators)
        public int IterEntry = -1; public Type? IterType; public bool IterRef, IterEnumerable, AsyncVoid, AsyncNoResult, AsyncValueTask; public AsyncBuilder? AsyncBuilder; public object? IterProto; // (a made one, copied for each call: no Activator)
        public Type DelegateType = null!;
        // the static signature when it has script classes (the delegate type has them erased to ScriptObject)
        public Type[]? SigParams; public Type? SigRet;
        public bool[]? SpanAt;
        public bool[]? ElemAt; // per parameter: the first of a `ref T x` parameter's two (array, index) (Compiler.ExpandElemArgs)
        public bool[]? CopyParam;
        public bool HasLambdas;
        public string? Name, NoInline;
        public LambdaInfo? DeclIn; // the function its declaration is in (a local function: its outside names are that function's) // the declared function's name, and why calls do not compile its body in place (prof)
        public CallExpr? ChainOnly; public string[]? ChainParams; // a constructor that only calls another: `C(T[] d) : this(d, 0) { }` (new C(x) calls that one: BindNew) // a nested lambda / function uses its names (an argument's box could outlive the call)
        public System.Collections.Generic.List<(ScriptField Field, int Param, object? Lit)>? InlineCtor; // a constructor that is only field stores (Compiler.IntoNew expands it) // per parameter: changed in place by the function (a struct argument is then copied)
        public Type?[]? RefAt; // per parameter: the element type of an out / ref parameter's cell (its declared type, not erased) // per parameter: the first of a span's three (Compiler.ExpandSpanArgs)
        public bool ParamsLast; // the last parameter is `params T[]` (Compiler.ExpandParams)
        public Expr?[]? Defaults; // per parameter: the default value (null: required)
        public string[]? ParamNames; // for named arguments (Compiler.PlaceNamed)
        public LambdaExpr? InlineBlock; // a small `{ ... }` body: calls compile a fresh copy of it in place (Compiler.InlineBlockCall)
        public LambdaExpr? InlineLam; // `=> expr` that only reads its parameters: calls compile a copy of it in place
        public int Entry;
        public int[] ParamSlots = Array.Empty<int>(); // value offset or refs index, by parameter type
        public int ResultSlot;                       // value offset or refs index, by result type
        public Type[] ParamTypes = Type.EmptyTypes;
        public Type ReturnType = typeof(void);
        public EhEntry[]? Eh;                         // the program's exception table (null: no try anywhere)
        public int ValBase, ValSize, RefBase, RefSize; // the lambda's own frame region (parameters, result, locals, temps)
        // Recursion: the lambda's slots are fixed places in the frame, so a call that arrives while the lambda is running
        // copies its region out first (Save) and puts it back when the nested call returns (Restore).
        // BusySlot is an int in the region itself: 1 while the lambda runs (saved and restored with the region, so it stays
        // 1 for the outer call when a nested one returns).
        public int BusySlot;
        public byte HostTier; public int HostEntry; // light path from C# (Compiler.HostCopy)
        public const int NestedMaxDepth = 64;
        public int MaxSteps; // SlimScript.MaxSteps of the script (0: no limit)
        public int InlinedAt; // compile time: call sites this function's body was inlined at (Compiler.InlineSites)
        public int MaxDepth = 100000; // how deep the script's lambdas may recurse (SlimScript.MaxDepth)
        public EnvLayout[]? Envs; // the captured scopes a delegate of it is bound to (MkClosure; null: plain MkLambda)

        // compile time: code positions that take this lambda's entry (0), busy slot (1), parameter slot i (2) or result slot (3);
        // written when the whole script is compiled (a call may come before the function's body)
        public System.Collections.Generic.List<(int Pos, int What, int Index)>? Fixups;

        [MethodImpl(MethodImplOptions.NoInlining)]
        public unsafe LamSaved Save(byte* s, object?[] refs, bool nested = false) => Save(s, refs, ValSize, RefSize, nested);

        /// <summary>Saves the first vlen value bytes / rlen references of the region (the slots in use at the call site).</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public unsafe LamSaved Save(byte* s, object?[] refs, int vlen, int rlen, bool nested = false)
        {
            // recursion depth of the whole frame, in its header. Calls inside one VM loop only use the heap; a call that starts
            // a VM loop of its own (from the host, or in a script with try) uses the native stack, so it stops earlier.
            int max = nested && MaxDepth > NestedMaxDepth ? NestedMaxDepth : MaxDepth;
            if (++*(int*)(s - 12) > max) { *(int*)(s - 12) = 0; throw new InvalidOperationException($"ラムダの呼び出しが深すぎます (上限 {max})"); }
            // reuse a saved-region object: every one of this lambda has the same sizes (a recursive function would
            // otherwise allocate two arrays per call)
            var sv = _nFree > 0 ? _free[--_nFree]! : new LamSaved { V = new byte[ValSize], R = new object?[RefSize] };
            sv.VLen = vlen; sv.RLen = rlen;
            fixed (byte* v = sv.V) CopyBytes(v, s + ValBase, vlen);
            // a few references: a plain loop (Array.Copy has a fixed cost of type checks on IL2CPP); many: Array.Copy (bulk)
            if (rlen > SmallRefs) Array.Copy(refs, RefBase, sv.R, 0, rlen);
            else { var to = sv.R; for (int i = 0; i < rlen; i++) Unsafe.As<RefSlot[]>(to)[i].V = refs[RefBase + i]; }
            return sv;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public unsafe void Restore(LamSaved sv, byte* s, object?[] refs)
        {
            if (*(int*)(s - 12) > 0) --*(int*)(s - 12);
            if (EnvSlots != null) { RestoreEnvs(sv, s, refs); return; }
            RestoreRegion(sv, s, refs);
        }

        public int[]? EnvSlots; // the Env slots of the scopes in its region (CompilerClosures)

        /// <summary>The returning call's open Envs keep its values; the caller's, closed at the call's start, are its slots again.</summary>
        [MethodImpl(MethodImplOptions.NoInlining)]
        unsafe void RestoreEnvs(LamSaved sv, byte* s, object?[] refs)
        {
            foreach (int slot in EnvSlots!) if (refs[slot] is Env e && !e.Closed) e.Close(s, refs);
            RestoreRegion(sv, s, refs);
            foreach (int slot in EnvSlots!) if (refs[slot] is Env e && e.Closed) e.Open(s, refs);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        unsafe void RestoreRegion(LamSaved sv, byte* s, object?[] refs)
        {
            int vlen = sv.VLen, rlen = sv.RLen;
            fixed (byte* v = sv.V) CopyBytes(s + ValBase, v, vlen);
            if (rlen <= SmallRefs)
            {
                var from = sv.R;
                for (int i = 0; i < rlen; i++) { Unsafe.As<RefSlot[]>(refs)[RefBase + i].V = from[i]; Unsafe.As<RefSlot[]>(from)[i].V = null; }
            }
            else
            {
                Array.Copy(sv.R, 0, refs, RefBase, rlen);
                Array.Clear(sv.R, 0, rlen); // do not keep the objects alive from the pool
            }
            if (_nFree == _free.Length) Array.Resize(ref _free, _free.Length * 2);
            _free[_nFree++] = sv;
        }

        /// <summary>A region copy: 8 bytes at a time when short (a variable-length CopyBlock is a memmove call on IL2CPP).</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        static unsafe void CopyBytes(byte* to, byte* from, int n)
        {
            if (n <= 64 && (n & 7) == 0) { for (int i = 0; i < n; i += 8) *(long*)(to + i) = *(long*)(from + i); }
            else Unsafe.CopyBlockUnaligned(to, from, (uint)n);
        }

        const int SmallRefs = 4;
        LamSaved?[] _free = new LamSaved?[4]; // saved-region objects to reuse (Save / Restore)
        int _nFree;

        Type? _closed;
        MethodInfo? _invoke;

        Lam? _proto; bool _std; // a made Lam to copy, and whether the delegate type is its Func / Action

        public unsafe Delegate Create(int* code, byte* s, object?[] refs, object?[] pool)
        {
            if (_proto != null)
            {
                var l = _proto.Copy();
                l.Code = code; l.S = s; l.Refs = refs; l.Pool = pool; l.Envs = null;
                return l.Self = _std ? l.Std() : Delegate.CreateDelegate(DelegateType, l, _invoke!);
            }
            if (_closed == null)
            {
                bool ret = ReturnType != typeof(void);
                int n = ParamTypes.Length;
                var open = ret ? LamShapes.F[n] : LamShapes.A[n];
                var args = ret ? Append(ParamTypes, ReturnType) : ParamTypes;
                _closed = args.Length == 0 ? open : open.MakeGenericType(args);
                _invoke = _closed.GetMethod("Invoke")!;
            }
            var lam = (Lam)Activator.CreateInstance(_closed)!;
            lam.Code = code; lam.S = s; lam.Refs = refs; lam.Pool = pool; lam.P = ParamSlots; lam.R = ResultSlot; lam.Nul = Compiler.NullableMask(ParamTypes, ReturnType);
            lam.Info = this; lam.HostTier = HostTier; lam.HostEntry = HostEntry;
            var d = lam.Self = Delegate.CreateDelegate(DelegateType, lam, _invoke!);
            if (Envs != null)
            {
                // closures: made again and again. The prototype keeps no frame (Create sets those fields on each copy)
                _std = lam.Std().GetType() == DelegateType;
                _proto = lam.Copy(); _proto.Code = null; _proto.S = null; _proto.Refs = null!; _proto.Pool = null!; _proto.Envs = null; _proto.Self = null;
            }
            return d;
        }

        static Type[] Append(Type[] a, Type b)
        {
            var r = new Type[a.Length + 1];
            a.CopyTo(r, 0);
            r[a.Length] = b;
            return r;
        }
    }

    /// <summary>
    /// The captured variables of one scope (a function / lambda body, a loop body) that a delegate may outlive
    /// (Compiler.EnvScope). Their slots are fixed (no other variable or temp uses them); EnvSlot is a reference slot that
    /// holds the Env of the scope instance running now.
    /// </summary>
    internal sealed class EnvLayout
    {
        public int EnvSlot;
        public System.Collections.Generic.List<(int Slot, int Size)> Vals = new System.Collections.Generic.List<(int, int)>();
        public System.Collections.Generic.List<int> Refs = new System.Collections.Generic.List<int>();
        public int ValBytes;
        // Lam.RunSwapped: what the slots held before an older instance's values went in (temps of the code running, or
        // nothing), put back after (one per layout, reused: a call of an older closure allocates nothing)
        public Env? Spare;
        public Env TakeSpare() { var e = Spare ?? new Env(this); Spare = null; return e; }
        public void Add(int slot, int size, bool isRef)
        {
            if (isRef) { if (!Refs.Contains(slot)) Refs.Add(slot); }
            else if (!Vals.Exists(v => v.Slot == slot)) { Vals.Add((slot, size)); ValBytes += size; }
        }
    }

    /// <summary>
    /// One instance of a scope's captured variables (Lua's upvalues): open while they are the frame's slots (its scope instance
    /// is the one running, or a delegate of it runs), closed (copied here) when the scope starts again. A delegate whose Env is
    /// closed puts the values into the slots around its run (Lam.RunSwapped).
    /// </summary>
    internal sealed unsafe class Env
    {
        public readonly EnvLayout L;
        public bool Closed;
        // the values when closed: in the Env itself when they fit (up to 32 value bytes, 2 references), else arrays
#pragma warning disable CS0169 // (used through fixed: the compiler does not see it)
        Small _sv;
#pragma warning restore CS0169
        object? _o0, _o1;
        // over 32 value bytes: a byte[]; over 2 references: an object?[] (its last element the byte[] when both)
        object? _x;
        byte[]? V => _x as byte[] ?? (_x is object?[] a && L.ValBytes > 32 ? (byte[])a[a.Length - 1]! : null);
        struct Small { public fixed byte B[32]; }
        public Env(EnvLayout l) { L = l; }

        public void Close(byte* s, object?[] refs)
        {
            var l = L;
            if (l.ValBytes > 0)
            {
                if (l.ValBytes > 32 && _x == null) Alloc();
                var big = V;
                fixed (byte* inl = _sv.B)
                fixed (byte* arr = big)
                {
                    byte* v = big == null ? inl : arr;
                    var vals = l.Vals;
                    for (int i = 0, o = 0; i < vals.Count; i++) { var (slot, size) = vals[i]; Unsafe.CopyBlockUnaligned(v + o, s + slot, (uint)size); o += size; }
                }
            }
            var rs = l.Refs;
            if (rs.Count <= 2) { if (rs.Count > 0) _o0 = refs[rs[0]]; if (rs.Count > 1) _o1 = refs[rs[1]]; }
            else { if (_x == null) Alloc(); var r = (object?[])_x!; for (int i = 0; i < rs.Count; i++) r[i] = refs[rs[i]]; }
            Closed = true;
        }

        void Alloc()
        {
            var l = L;
            byte[]? v = l.ValBytes > 32 ? new byte[l.ValBytes] : null;
            if (l.Refs.Count <= 2) { _x = v; return; }
            var r = new object?[l.Refs.Count + (v != null ? 1 : 0)];
            if (v != null) r[r.Length - 1] = v;
            _x = r;
        }

        public void Open(byte* s, object?[] refs)
        {
            if (!Closed) return;
            var l = L;
            if (l.ValBytes > 0)
            {
                var big = V;
                fixed (byte* inl = _sv.B)
                fixed (byte* arr = big)
                {
                    byte* v = big == null ? inl : arr;
                    var vals = l.Vals;
                    for (int i = 0, o = 0; i < vals.Count; i++) { var (slot, size) = vals[i]; Unsafe.CopyBlockUnaligned(s + slot, v + o, (uint)size); o += size; }
                }
            }
            var rs = l.Refs;
            if (rs.Count <= 2) { if (rs.Count > 0) { refs[rs[0]] = _o0; _o0 = null; } if (rs.Count > 1) { refs[rs[1]] = _o1; _o1 = null; } }
            else { var r = (object?[])_x!; for (int i = 0; i < rs.Count; i++) { refs[rs[i]] = r[i]; r[i] = null; } }
            Closed = false;
        }
    }

    /// <summary>A lambda's frame region, copied out around a recursive call.</summary>
    internal sealed class LamSaved { public byte[] V = null!; public object?[] R = null!; public int VLen, RLen; }

    /// <summary>Delegate target: writes the arguments into the lambda's parameter slots and runs its code.</summary>
    [Unity.IL2CPP.CompilerServices.Il2CppSetOption(Unity.IL2CPP.CompilerServices.Option.NullChecks, false)]
    [Unity.IL2CPP.CompilerServices.Il2CppSetOption(Unity.IL2CPP.CompilerServices.Option.ArrayBoundsChecks, false)]
    internal abstract unsafe class Lam
    {
        public int* Code; public byte* S; public object?[] Refs = null!; public object?[] Pool = null!; // Refs keeps the frame (and program) alive
        public int[] P = null!; public int R; public int Nul; // see ScriptProgram.Nul (the entry and exception table: Info's)

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        protected void W<T>(int slot, T v, int i)
        {
            if (Slot.IsRef<T>((Nul >> i & 1) != 0)) Refs[slot] = v;
            else
            {
                if (Unsafe.SizeOf<T>() < sizeof(int)) *(long*)(S + slot) = 0; // bool/char are read as int
                Unsafe.Write(S + slot, v);
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        protected T Rd<T>() => Slot.IsRef<T>(Nul < 0) ? (T)Refs[R]! : Unsafe.Read<T>(S + R);

        public LambdaInfo Info = null!;
        // the delegate made for it: CallL runs the lambda in the VM only for this one (a delegate combined with others
        // (+=, an event) has the last one's Target too, and must call them all: the host's Invoke)
        public Delegate? Self;

        /// <summary>A Func / Action of its Invoke (no reflection: closures are made per scope instance).</summary>
        internal abstract Delegate Std();
        internal Lam Copy() => (Lam)MemberwiseClone();

        /// <summary>The lambda is running on this frame (see <see cref="LambdaInfo.BusySlot"/>).</summary>
        internal bool Busy
        {
            [MethodImpl(MethodImplOptions.AggressiveInlining)] get => *(int*)(S + Info.BusySlot) != 0;
            [MethodImpl(MethodImplOptions.AggressiveInlining)] set => *(int*)(S + Info.BusySlot) = value ? 1 : 0;
        }

        // light path from C# (Compiler.HostCopy): 1 pure body, 2 body that calls host code; 0 none
        public byte HostTier; public int HostEntry;

        /// <summary>Tier 2: marks the lambda as running (a call back from the host code then takes the general path) and runs the copy.</summary>
        protected void RunLeaf()
        {
            Busy = true;
            try { Vm.Exec(Code, S, Refs, Pool, HostEntry); }
            catch { Busy = false; VmHelpers.LightFailed(Info, S, Refs, Pool); throw; }
            Busy = false;
        }

        internal LamSaved Save() => Info.Save(S, Refs, true);
        internal void Restore(LamSaved sv) => Info.Restore(sv, S, Refs);

        /// <summary>Runs the lambda's code in a VM loop of its own (a call from C#).</summary>
        internal void Run()
        {
            if (Info.Disposed) ScriptProgram.ThrowDisposed();
            if (Info.MaxSteps > 0) *(int*)(S - 16) = Info.MaxSteps; // the loop limit counts again for each call from the host
            if (Envs == null || EnvsReady()) VmHelpers.RunNested(Info, Code, S, Refs, Pool);
            else RunSwapped();
        }

        public object? Envs; // the scope instances it captured (MkClosure): an Env, or an Env[] when there are several

        internal Env Env(int i) => Envs is Env e ? e : ((Env[])Envs!)[i];

        /// <summary>Every Env is the one in its slot (reopened if closed there): the code reads the slots as they are.</summary>
        internal bool EnvsReady()
        {
            if (Envs is Env one) return Ready(one);
            foreach (var e in (Env[])Envs!) if (!Ready(e)) return false;
            return true;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        bool Ready(Env e)
        {
            if (!ReferenceEquals(Refs[e.L.EnvSlot], e)) return false;
            if (e.Closed) e.Open(S, Refs);
            return true;
        }

        /// <summary>Envs of other scope instances: their values go into the slots for the run (the instance there is closed and put back after).</summary>
        [MethodImpl(MethodImplOptions.NoInlining)]
        void RunSwapped()
        {
            if (Envs is Env one) { RunSwapped1(one); return; }
            var envs = (Env[])Envs!;
            var prev = new object?[envs.Length];
            Env?[]? keeps = null;
            for (int i = 0; i < envs.Length; i++)
            {
                var e = envs[i];
                int slot = e.L.EnvSlot;
                var cur = Refs[slot] as Env;
                if (ReferenceEquals(cur, e)) { if (e.Closed) e.Open(S, Refs); prev[i] = e; continue; }
                if (cur != null && !cur.Closed) cur.Close(S, Refs);
                else { var keep = e.L.TakeSpare(); keep.Close(S, Refs); keeps ??= new Env?[envs.Length]; keeps[i] = keep; } // (see RunSwapped1)
                prev[i] = cur;
                e.Open(S, Refs); Refs[slot] = e;
            }
            try { VmHelpers.RunNested(Info, Code, S, Refs, Pool); }
            finally
            {
                for (int i = envs.Length - 1; i >= 0; i--)
                {
                    var e = envs[i];
                    if (ReferenceEquals(prev[i], e)) continue;
                    int slot = e.L.EnvSlot;
                    if (ReferenceEquals(Refs[slot], e) && !e.Closed) e.Close(S, Refs);
                    var p = prev[i] as Env;
                    Refs[slot] = p;
                    if (keeps?[i] is Env k) { k.Open(S, Refs); e.L.Spare = k; }
                    else p!.Open(S, Refs);
                }
            }
        }

        /// <summary>RunSwapped for one Env (no arrays: a call of an older instance's closure allocates nothing).</summary>
        void RunSwapped1(Env e)
        {
            int slot = e.L.EnvSlot;
            var cur = Refs[slot] as Env;
            Env? keep = null;
            if (cur != null && !cur.Closed) cur.Close(S, Refs);
            else { keep = e.L.TakeSpare(); keep.Close(S, Refs); } // the slots are not an instance's: keep what they hold
            e.Open(S, Refs); Refs[slot] = e;
            try { VmHelpers.RunNested(Info, Code, S, Refs, Pool); }
            finally
            {
                if (ReferenceEquals(Refs[slot], e) && !e.Closed) e.Close(S, Refs);
                Refs[slot] = cur;
                if (keep != null) { keep.Open(S, Refs); e.L.Spare = keep; }
                else cur!.Open(S, Refs);
            }
        }
    }

    [Unity.IL2CPP.CompilerServices.Il2CppSetOption(Unity.IL2CPP.CompilerServices.Option.NullChecks, false)]
    [Unity.IL2CPP.CompilerServices.Il2CppSetOption(Unity.IL2CPP.CompilerServices.Option.ArrayBoundsChecks, false)]
    internal sealed unsafe class LamA0 : Lam
    {
        internal override System.Delegate Std() => new System.Action(Invoke);
        public void Invoke()
        {
            if (Info.Disposed) ScriptProgram.ThrowDisposed();
            if (HostTier == 1 && (Envs == null || EnvsReady())) { Vm.Exec(Code, S, Refs, Pool, HostEntry); return; }
            if (HostTier == 2 && !Busy && (Envs == null || EnvsReady())) { RunLeaf(); return; }
            var sv = Busy ? Save() : null;
            Busy = true;
            if (sv == null) { Run(); Busy = false; return; }
            try { Run(); } finally { Restore(sv); }
        }
    }
    [Unity.IL2CPP.CompilerServices.Il2CppSetOption(Unity.IL2CPP.CompilerServices.Option.NullChecks, false)]
    [Unity.IL2CPP.CompilerServices.Il2CppSetOption(Unity.IL2CPP.CompilerServices.Option.ArrayBoundsChecks, false)]
    internal sealed unsafe class LamA1<T1> : Lam
    {
        internal override System.Delegate Std() => new System.Action<T1>(Invoke);
        public void Invoke(T1 a1)
        {
            if (Info.Disposed) ScriptProgram.ThrowDisposed();
            if (HostTier == 1 && (Envs == null || EnvsReady())) { W(P[0], a1, 0); Vm.Exec(Code, S, Refs, Pool, HostEntry); return; }
            if (HostTier == 2 && !Busy && (Envs == null || EnvsReady())) { W(P[0], a1, 0); RunLeaf(); return; }
            var sv = Busy ? Save() : null;
            Busy = true;
            W(P[0], a1, 0); if (sv == null) { Run(); Busy = false; return; }
            try { Run(); } finally { Restore(sv); }
        }
    }
    [Unity.IL2CPP.CompilerServices.Il2CppSetOption(Unity.IL2CPP.CompilerServices.Option.NullChecks, false)]
    [Unity.IL2CPP.CompilerServices.Il2CppSetOption(Unity.IL2CPP.CompilerServices.Option.ArrayBoundsChecks, false)]
    internal sealed unsafe class LamA2<T1, T2> : Lam
    {
        internal override System.Delegate Std() => new System.Action<T1, T2>(Invoke);
        public void Invoke(T1 a1, T2 a2)
        {
            if (Info.Disposed) ScriptProgram.ThrowDisposed();
            if (HostTier == 1 && (Envs == null || EnvsReady())) { W(P[0], a1, 0); W(P[1], a2, 1); Vm.Exec(Code, S, Refs, Pool, HostEntry); return; }
            if (HostTier == 2 && !Busy && (Envs == null || EnvsReady())) { W(P[0], a1, 0); W(P[1], a2, 1); RunLeaf(); return; }
            var sv = Busy ? Save() : null;
            Busy = true;
            W(P[0], a1, 0); W(P[1], a2, 1); if (sv == null) { Run(); Busy = false; return; }
            try { Run(); } finally { Restore(sv); }
        }
    }
    [Unity.IL2CPP.CompilerServices.Il2CppSetOption(Unity.IL2CPP.CompilerServices.Option.NullChecks, false)]
    [Unity.IL2CPP.CompilerServices.Il2CppSetOption(Unity.IL2CPP.CompilerServices.Option.ArrayBoundsChecks, false)]
    internal sealed unsafe class LamA3<T1, T2, T3> : Lam
    {
        internal override System.Delegate Std() => new System.Action<T1, T2, T3>(Invoke);
        public void Invoke(T1 a1, T2 a2, T3 a3)
        {
            if (Info.Disposed) ScriptProgram.ThrowDisposed();
            if (HostTier == 1 && (Envs == null || EnvsReady())) { W(P[0], a1, 0); W(P[1], a2, 1); W(P[2], a3, 2); Vm.Exec(Code, S, Refs, Pool, HostEntry); return; }
            if (HostTier == 2 && !Busy && (Envs == null || EnvsReady())) { W(P[0], a1, 0); W(P[1], a2, 1); W(P[2], a3, 2); RunLeaf(); return; }
            var sv = Busy ? Save() : null;
            Busy = true;
            W(P[0], a1, 0); W(P[1], a2, 1); W(P[2], a3, 2); if (sv == null) { Run(); Busy = false; return; }
            try { Run(); } finally { Restore(sv); }
        }
    }
    [Unity.IL2CPP.CompilerServices.Il2CppSetOption(Unity.IL2CPP.CompilerServices.Option.NullChecks, false)]
    [Unity.IL2CPP.CompilerServices.Il2CppSetOption(Unity.IL2CPP.CompilerServices.Option.ArrayBoundsChecks, false)]
    internal sealed unsafe class LamA4<T1, T2, T3, T4> : Lam
    {
        internal override System.Delegate Std() => new System.Action<T1, T2, T3, T4>(Invoke);
        public void Invoke(T1 a1, T2 a2, T3 a3, T4 a4)
        {
            if (Info.Disposed) ScriptProgram.ThrowDisposed();
            if (HostTier == 1 && (Envs == null || EnvsReady())) { W(P[0], a1, 0); W(P[1], a2, 1); W(P[2], a3, 2); W(P[3], a4, 3); Vm.Exec(Code, S, Refs, Pool, HostEntry); return; }
            if (HostTier == 2 && !Busy && (Envs == null || EnvsReady())) { W(P[0], a1, 0); W(P[1], a2, 1); W(P[2], a3, 2); W(P[3], a4, 3); RunLeaf(); return; }
            var sv = Busy ? Save() : null;
            Busy = true;
            W(P[0], a1, 0); W(P[1], a2, 1); W(P[2], a3, 2); W(P[3], a4, 3); if (sv == null) { Run(); Busy = false; return; }
            try { Run(); } finally { Restore(sv); }
        }
    }
    [Unity.IL2CPP.CompilerServices.Il2CppSetOption(Unity.IL2CPP.CompilerServices.Option.NullChecks, false)]
    [Unity.IL2CPP.CompilerServices.Il2CppSetOption(Unity.IL2CPP.CompilerServices.Option.ArrayBoundsChecks, false)]
    internal sealed unsafe class LamF0<TR> : Lam
    {
        internal override System.Delegate Std() => new System.Func<TR>(Invoke);
        public TR Invoke()
        {
            if (Info.Disposed) ScriptProgram.ThrowDisposed();
            if (HostTier == 1 && (Envs == null || EnvsReady())) { Vm.Exec(Code, S, Refs, Pool, HostEntry); return Rd<TR>(); }
            if (HostTier == 2 && !Busy && (Envs == null || EnvsReady())) { RunLeaf(); return Rd<TR>(); }
            var sv = Busy ? Save() : null;
            Busy = true;
            if (sv == null) { Run(); Busy = false; return Rd<TR>(); }
            try { Run(); return Rd<TR>(); } finally { Restore(sv); }
        }
    }
    [Unity.IL2CPP.CompilerServices.Il2CppSetOption(Unity.IL2CPP.CompilerServices.Option.NullChecks, false)]
    [Unity.IL2CPP.CompilerServices.Il2CppSetOption(Unity.IL2CPP.CompilerServices.Option.ArrayBoundsChecks, false)]
    internal sealed unsafe class LamF1<T1, TR> : Lam
    {
        internal override System.Delegate Std() => new System.Func<T1, TR>(Invoke);
        public TR Invoke(T1 a1)
        {
            if (Info.Disposed) ScriptProgram.ThrowDisposed();
            if (HostTier == 1 && (Envs == null || EnvsReady())) { W(P[0], a1, 0); Vm.Exec(Code, S, Refs, Pool, HostEntry); return Rd<TR>(); }
            if (HostTier == 2 && !Busy && (Envs == null || EnvsReady())) { W(P[0], a1, 0); RunLeaf(); return Rd<TR>(); }
            var sv = Busy ? Save() : null;
            Busy = true;
            W(P[0], a1, 0); if (sv == null) { Run(); Busy = false; return Rd<TR>(); }
            try { Run(); return Rd<TR>(); } finally { Restore(sv); }
        }
    }
    [Unity.IL2CPP.CompilerServices.Il2CppSetOption(Unity.IL2CPP.CompilerServices.Option.NullChecks, false)]
    [Unity.IL2CPP.CompilerServices.Il2CppSetOption(Unity.IL2CPP.CompilerServices.Option.ArrayBoundsChecks, false)]
    internal sealed unsafe class LamF2<T1, T2, TR> : Lam
    {
        internal override System.Delegate Std() => new System.Func<T1, T2, TR>(Invoke);
        public TR Invoke(T1 a1, T2 a2)
        {
            if (Info.Disposed) ScriptProgram.ThrowDisposed();
            if (HostTier == 1 && (Envs == null || EnvsReady())) { W(P[0], a1, 0); W(P[1], a2, 1); Vm.Exec(Code, S, Refs, Pool, HostEntry); return Rd<TR>(); }
            if (HostTier == 2 && !Busy && (Envs == null || EnvsReady())) { W(P[0], a1, 0); W(P[1], a2, 1); RunLeaf(); return Rd<TR>(); }
            var sv = Busy ? Save() : null;
            Busy = true;
            W(P[0], a1, 0); W(P[1], a2, 1); if (sv == null) { Run(); Busy = false; return Rd<TR>(); }
            try { Run(); return Rd<TR>(); } finally { Restore(sv); }
        }
    }
    [Unity.IL2CPP.CompilerServices.Il2CppSetOption(Unity.IL2CPP.CompilerServices.Option.NullChecks, false)]
    [Unity.IL2CPP.CompilerServices.Il2CppSetOption(Unity.IL2CPP.CompilerServices.Option.ArrayBoundsChecks, false)]
    internal sealed unsafe class LamF3<T1, T2, T3, TR> : Lam
    {
        internal override System.Delegate Std() => new System.Func<T1, T2, T3, TR>(Invoke);
        public TR Invoke(T1 a1, T2 a2, T3 a3)
        {
            if (Info.Disposed) ScriptProgram.ThrowDisposed();
            if (HostTier == 1 && (Envs == null || EnvsReady())) { W(P[0], a1, 0); W(P[1], a2, 1); W(P[2], a3, 2); Vm.Exec(Code, S, Refs, Pool, HostEntry); return Rd<TR>(); }
            if (HostTier == 2 && !Busy && (Envs == null || EnvsReady())) { W(P[0], a1, 0); W(P[1], a2, 1); W(P[2], a3, 2); RunLeaf(); return Rd<TR>(); }
            var sv = Busy ? Save() : null;
            Busy = true;
            W(P[0], a1, 0); W(P[1], a2, 1); W(P[2], a3, 2); if (sv == null) { Run(); Busy = false; return Rd<TR>(); }
            try { Run(); return Rd<TR>(); } finally { Restore(sv); }
        }
    }
    [Unity.IL2CPP.CompilerServices.Il2CppSetOption(Unity.IL2CPP.CompilerServices.Option.NullChecks, false)]
    [Unity.IL2CPP.CompilerServices.Il2CppSetOption(Unity.IL2CPP.CompilerServices.Option.ArrayBoundsChecks, false)]
    internal sealed unsafe class LamF4<T1, T2, T3, T4, TR> : Lam
    {
        internal override System.Delegate Std() => new System.Func<T1, T2, T3, T4, TR>(Invoke);
        public TR Invoke(T1 a1, T2 a2, T3 a3, T4 a4)
        {
            if (Info.Disposed) ScriptProgram.ThrowDisposed();
            if (HostTier == 1 && (Envs == null || EnvsReady())) { W(P[0], a1, 0); W(P[1], a2, 1); W(P[2], a3, 2); W(P[3], a4, 3); Vm.Exec(Code, S, Refs, Pool, HostEntry); return Rd<TR>(); }
            if (HostTier == 2 && !Busy && (Envs == null || EnvsReady())) { W(P[0], a1, 0); W(P[1], a2, 1); W(P[2], a3, 2); W(P[3], a4, 3); RunLeaf(); return Rd<TR>(); }
            var sv = Busy ? Save() : null;
            Busy = true;
            W(P[0], a1, 0); W(P[1], a2, 1); W(P[2], a3, 2); W(P[3], a4, 3); if (sv == null) { Run(); Busy = false; return Rd<TR>(); }
            try { Run(); return Rd<TR>(); } finally { Restore(sv); }
        }
    }
    // 5 to 8 parameters: script functions only (no AotHint shapes)
    [Unity.IL2CPP.CompilerServices.Il2CppSetOption(Unity.IL2CPP.CompilerServices.Option.NullChecks, false)]
    internal sealed unsafe class LamA5<T1, T2, T3, T4, T5> : Lam
    {
        internal override System.Delegate Std() => new System.Action<T1, T2, T3, T4, T5>(Invoke);
        public void Invoke(T1 a1, T2 a2, T3 a3, T4 a4, T5 a5)
        {
            if (Info.Disposed) ScriptProgram.ThrowDisposed();
            if (HostTier == 1 && (Envs == null || EnvsReady())) { W(P[0], a1, 0); W(P[1], a2, 1); W(P[2], a3, 2); W(P[3], a4, 3); W(P[4], a5, 4); Vm.Exec(Code, S, Refs, Pool, HostEntry); return; }
            if (HostTier == 2 && !Busy && (Envs == null || EnvsReady())) { W(P[0], a1, 0); W(P[1], a2, 1); W(P[2], a3, 2); W(P[3], a4, 3); W(P[4], a5, 4); RunLeaf(); return; }
            var sv = Busy ? Save() : null;
            Busy = true;
            W(P[0], a1, 0); W(P[1], a2, 1); W(P[2], a3, 2); W(P[3], a4, 3); W(P[4], a5, 4); if (sv == null) { Run(); Busy = false; return; }
            try { Run(); } finally { Restore(sv); }
        }
    }
    [Unity.IL2CPP.CompilerServices.Il2CppSetOption(Unity.IL2CPP.CompilerServices.Option.NullChecks, false)]
    internal sealed unsafe class LamF5<T1, T2, T3, T4, T5, TR> : Lam
    {
        internal override System.Delegate Std() => new System.Func<T1, T2, T3, T4, T5, TR>(Invoke);
        public TR Invoke(T1 a1, T2 a2, T3 a3, T4 a4, T5 a5)
        {
            if (Info.Disposed) ScriptProgram.ThrowDisposed();
            if (HostTier == 1 && (Envs == null || EnvsReady())) { W(P[0], a1, 0); W(P[1], a2, 1); W(P[2], a3, 2); W(P[3], a4, 3); W(P[4], a5, 4); Vm.Exec(Code, S, Refs, Pool, HostEntry); return Rd<TR>(); }
            if (HostTier == 2 && !Busy && (Envs == null || EnvsReady())) { W(P[0], a1, 0); W(P[1], a2, 1); W(P[2], a3, 2); W(P[3], a4, 3); W(P[4], a5, 4); RunLeaf(); return Rd<TR>(); }
            var sv = Busy ? Save() : null;
            Busy = true;
            W(P[0], a1, 0); W(P[1], a2, 1); W(P[2], a3, 2); W(P[3], a4, 3); W(P[4], a5, 4); if (sv == null) { Run(); Busy = false; return Rd<TR>(); }
            try { Run(); return Rd<TR>(); } finally { Restore(sv); }
        }
    }
    [Unity.IL2CPP.CompilerServices.Il2CppSetOption(Unity.IL2CPP.CompilerServices.Option.NullChecks, false)]
    internal sealed unsafe class LamA6<T1, T2, T3, T4, T5, T6> : Lam
    {
        internal override System.Delegate Std() => new System.Action<T1, T2, T3, T4, T5, T6>(Invoke);
        public void Invoke(T1 a1, T2 a2, T3 a3, T4 a4, T5 a5, T6 a6)
        {
            if (Info.Disposed) ScriptProgram.ThrowDisposed();
            if (HostTier == 1 && (Envs == null || EnvsReady())) { W(P[0], a1, 0); W(P[1], a2, 1); W(P[2], a3, 2); W(P[3], a4, 3); W(P[4], a5, 4); W(P[5], a6, 5); Vm.Exec(Code, S, Refs, Pool, HostEntry); return; }
            if (HostTier == 2 && !Busy && (Envs == null || EnvsReady())) { W(P[0], a1, 0); W(P[1], a2, 1); W(P[2], a3, 2); W(P[3], a4, 3); W(P[4], a5, 4); W(P[5], a6, 5); RunLeaf(); return; }
            var sv = Busy ? Save() : null;
            Busy = true;
            W(P[0], a1, 0); W(P[1], a2, 1); W(P[2], a3, 2); W(P[3], a4, 3); W(P[4], a5, 4); W(P[5], a6, 5); if (sv == null) { Run(); Busy = false; return; }
            try { Run(); } finally { Restore(sv); }
        }
    }
    [Unity.IL2CPP.CompilerServices.Il2CppSetOption(Unity.IL2CPP.CompilerServices.Option.NullChecks, false)]
    internal sealed unsafe class LamF6<T1, T2, T3, T4, T5, T6, TR> : Lam
    {
        internal override System.Delegate Std() => new System.Func<T1, T2, T3, T4, T5, T6, TR>(Invoke);
        public TR Invoke(T1 a1, T2 a2, T3 a3, T4 a4, T5 a5, T6 a6)
        {
            if (Info.Disposed) ScriptProgram.ThrowDisposed();
            if (HostTier == 1 && (Envs == null || EnvsReady())) { W(P[0], a1, 0); W(P[1], a2, 1); W(P[2], a3, 2); W(P[3], a4, 3); W(P[4], a5, 4); W(P[5], a6, 5); Vm.Exec(Code, S, Refs, Pool, HostEntry); return Rd<TR>(); }
            if (HostTier == 2 && !Busy && (Envs == null || EnvsReady())) { W(P[0], a1, 0); W(P[1], a2, 1); W(P[2], a3, 2); W(P[3], a4, 3); W(P[4], a5, 4); W(P[5], a6, 5); RunLeaf(); return Rd<TR>(); }
            var sv = Busy ? Save() : null;
            Busy = true;
            W(P[0], a1, 0); W(P[1], a2, 1); W(P[2], a3, 2); W(P[3], a4, 3); W(P[4], a5, 4); W(P[5], a6, 5); if (sv == null) { Run(); Busy = false; return Rd<TR>(); }
            try { Run(); return Rd<TR>(); } finally { Restore(sv); }
        }
    }
    [Unity.IL2CPP.CompilerServices.Il2CppSetOption(Unity.IL2CPP.CompilerServices.Option.NullChecks, false)]
    internal sealed unsafe class LamA7<T1, T2, T3, T4, T5, T6, T7> : Lam
    {
        internal override System.Delegate Std() => new System.Action<T1, T2, T3, T4, T5, T6, T7>(Invoke);
        public void Invoke(T1 a1, T2 a2, T3 a3, T4 a4, T5 a5, T6 a6, T7 a7)
        {
            if (Info.Disposed) ScriptProgram.ThrowDisposed();
            if (HostTier == 1 && (Envs == null || EnvsReady())) { W(P[0], a1, 0); W(P[1], a2, 1); W(P[2], a3, 2); W(P[3], a4, 3); W(P[4], a5, 4); W(P[5], a6, 5); W(P[6], a7, 6); Vm.Exec(Code, S, Refs, Pool, HostEntry); return; }
            if (HostTier == 2 && !Busy && (Envs == null || EnvsReady())) { W(P[0], a1, 0); W(P[1], a2, 1); W(P[2], a3, 2); W(P[3], a4, 3); W(P[4], a5, 4); W(P[5], a6, 5); W(P[6], a7, 6); RunLeaf(); return; }
            var sv = Busy ? Save() : null;
            Busy = true;
            W(P[0], a1, 0); W(P[1], a2, 1); W(P[2], a3, 2); W(P[3], a4, 3); W(P[4], a5, 4); W(P[5], a6, 5); W(P[6], a7, 6); if (sv == null) { Run(); Busy = false; return; }
            try { Run(); } finally { Restore(sv); }
        }
    }
    [Unity.IL2CPP.CompilerServices.Il2CppSetOption(Unity.IL2CPP.CompilerServices.Option.NullChecks, false)]
    internal sealed unsafe class LamF7<T1, T2, T3, T4, T5, T6, T7, TR> : Lam
    {
        internal override System.Delegate Std() => new System.Func<T1, T2, T3, T4, T5, T6, T7, TR>(Invoke);
        public TR Invoke(T1 a1, T2 a2, T3 a3, T4 a4, T5 a5, T6 a6, T7 a7)
        {
            if (Info.Disposed) ScriptProgram.ThrowDisposed();
            if (HostTier == 1 && (Envs == null || EnvsReady())) { W(P[0], a1, 0); W(P[1], a2, 1); W(P[2], a3, 2); W(P[3], a4, 3); W(P[4], a5, 4); W(P[5], a6, 5); W(P[6], a7, 6); Vm.Exec(Code, S, Refs, Pool, HostEntry); return Rd<TR>(); }
            if (HostTier == 2 && !Busy && (Envs == null || EnvsReady())) { W(P[0], a1, 0); W(P[1], a2, 1); W(P[2], a3, 2); W(P[3], a4, 3); W(P[4], a5, 4); W(P[5], a6, 5); W(P[6], a7, 6); RunLeaf(); return Rd<TR>(); }
            var sv = Busy ? Save() : null;
            Busy = true;
            W(P[0], a1, 0); W(P[1], a2, 1); W(P[2], a3, 2); W(P[3], a4, 3); W(P[4], a5, 4); W(P[5], a6, 5); W(P[6], a7, 6); if (sv == null) { Run(); Busy = false; return Rd<TR>(); }
            try { Run(); return Rd<TR>(); } finally { Restore(sv); }
        }
    }
    [Unity.IL2CPP.CompilerServices.Il2CppSetOption(Unity.IL2CPP.CompilerServices.Option.NullChecks, false)]
    internal sealed unsafe class LamA8<T1, T2, T3, T4, T5, T6, T7, T8> : Lam
    {
        internal override System.Delegate Std() => new System.Action<T1, T2, T3, T4, T5, T6, T7, T8>(Invoke);
        public void Invoke(T1 a1, T2 a2, T3 a3, T4 a4, T5 a5, T6 a6, T7 a7, T8 a8)
        {
            if (Info.Disposed) ScriptProgram.ThrowDisposed();
            if (HostTier == 1 && (Envs == null || EnvsReady())) { W(P[0], a1, 0); W(P[1], a2, 1); W(P[2], a3, 2); W(P[3], a4, 3); W(P[4], a5, 4); W(P[5], a6, 5); W(P[6], a7, 6); W(P[7], a8, 7); Vm.Exec(Code, S, Refs, Pool, HostEntry); return; }
            if (HostTier == 2 && !Busy && (Envs == null || EnvsReady())) { W(P[0], a1, 0); W(P[1], a2, 1); W(P[2], a3, 2); W(P[3], a4, 3); W(P[4], a5, 4); W(P[5], a6, 5); W(P[6], a7, 6); W(P[7], a8, 7); RunLeaf(); return; }
            var sv = Busy ? Save() : null;
            Busy = true;
            W(P[0], a1, 0); W(P[1], a2, 1); W(P[2], a3, 2); W(P[3], a4, 3); W(P[4], a5, 4); W(P[5], a6, 5); W(P[6], a7, 6); W(P[7], a8, 7); if (sv == null) { Run(); Busy = false; return; }
            try { Run(); } finally { Restore(sv); }
        }
    }
    [Unity.IL2CPP.CompilerServices.Il2CppSetOption(Unity.IL2CPP.CompilerServices.Option.NullChecks, false)]
    internal sealed unsafe class LamF8<T1, T2, T3, T4, T5, T6, T7, T8, TR> : Lam
    {
        internal override System.Delegate Std() => new System.Func<T1, T2, T3, T4, T5, T6, T7, T8, TR>(Invoke);
        public TR Invoke(T1 a1, T2 a2, T3 a3, T4 a4, T5 a5, T6 a6, T7 a7, T8 a8)
        {
            if (Info.Disposed) ScriptProgram.ThrowDisposed();
            if (HostTier == 1 && (Envs == null || EnvsReady())) { W(P[0], a1, 0); W(P[1], a2, 1); W(P[2], a3, 2); W(P[3], a4, 3); W(P[4], a5, 4); W(P[5], a6, 5); W(P[6], a7, 6); W(P[7], a8, 7); Vm.Exec(Code, S, Refs, Pool, HostEntry); return Rd<TR>(); }
            if (HostTier == 2 && !Busy && (Envs == null || EnvsReady())) { W(P[0], a1, 0); W(P[1], a2, 1); W(P[2], a3, 2); W(P[3], a4, 3); W(P[4], a5, 4); W(P[5], a6, 5); W(P[6], a7, 6); W(P[7], a8, 7); RunLeaf(); return Rd<TR>(); }
            var sv = Busy ? Save() : null;
            Busy = true;
            W(P[0], a1, 0); W(P[1], a2, 1); W(P[2], a3, 2); W(P[3], a4, 3); W(P[4], a5, 4); W(P[5], a6, 5); W(P[6], a7, 6); W(P[7], a8, 7); if (sv == null) { Run(); Busy = false; return Rd<TR>(); }
            try { Run(); return Rd<TR>(); } finally { Restore(sv); }
        }
    }
    [Unity.IL2CPP.CompilerServices.Il2CppSetOption(Unity.IL2CPP.CompilerServices.Option.NullChecks, false)]
    internal sealed unsafe class LamA9<T1, T2, T3, T4, T5, T6, T7, T8, T9> : Lam
    {
        internal override System.Delegate Std() => new System.Action<T1, T2, T3, T4, T5, T6, T7, T8, T9>(Invoke);
        public void Invoke(T1 a1, T2 a2, T3 a3, T4 a4, T5 a5, T6 a6, T7 a7, T8 a8, T9 a9)
        {
            if (Info.Disposed) ScriptProgram.ThrowDisposed();
            if (HostTier == 1 && (Envs == null || EnvsReady())) { W(P[0], a1, 0); W(P[1], a2, 1); W(P[2], a3, 2); W(P[3], a4, 3); W(P[4], a5, 4); W(P[5], a6, 5); W(P[6], a7, 6); W(P[7], a8, 7); W(P[8], a9, 8); Vm.Exec(Code, S, Refs, Pool, HostEntry); return; }
            if (HostTier == 2 && !Busy && (Envs == null || EnvsReady())) { W(P[0], a1, 0); W(P[1], a2, 1); W(P[2], a3, 2); W(P[3], a4, 3); W(P[4], a5, 4); W(P[5], a6, 5); W(P[6], a7, 6); W(P[7], a8, 7); W(P[8], a9, 8); RunLeaf(); return; }
            var sv = Busy ? Save() : null;
            Busy = true;
            W(P[0], a1, 0); W(P[1], a2, 1); W(P[2], a3, 2); W(P[3], a4, 3); W(P[4], a5, 4); W(P[5], a6, 5); W(P[6], a7, 6); W(P[7], a8, 7); W(P[8], a9, 8); if (sv == null) { Run(); Busy = false; return; }
            try { Run(); } finally { Restore(sv); }
        }
    }
    [Unity.IL2CPP.CompilerServices.Il2CppSetOption(Unity.IL2CPP.CompilerServices.Option.NullChecks, false)]
    internal sealed unsafe class LamF9<T1, T2, T3, T4, T5, T6, T7, T8, T9, TR> : Lam
    {
        internal override System.Delegate Std() => new System.Func<T1, T2, T3, T4, T5, T6, T7, T8, T9, TR>(Invoke);
        public TR Invoke(T1 a1, T2 a2, T3 a3, T4 a4, T5 a5, T6 a6, T7 a7, T8 a8, T9 a9)
        {
            if (Info.Disposed) ScriptProgram.ThrowDisposed();
            if (HostTier == 1 && (Envs == null || EnvsReady())) { W(P[0], a1, 0); W(P[1], a2, 1); W(P[2], a3, 2); W(P[3], a4, 3); W(P[4], a5, 4); W(P[5], a6, 5); W(P[6], a7, 6); W(P[7], a8, 7); W(P[8], a9, 8); Vm.Exec(Code, S, Refs, Pool, HostEntry); return Rd<TR>(); }
            if (HostTier == 2 && !Busy && (Envs == null || EnvsReady())) { W(P[0], a1, 0); W(P[1], a2, 1); W(P[2], a3, 2); W(P[3], a4, 3); W(P[4], a5, 4); W(P[5], a6, 5); W(P[6], a7, 6); W(P[7], a8, 7); W(P[8], a9, 8); RunLeaf(); return Rd<TR>(); }
            var sv = Busy ? Save() : null;
            Busy = true;
            W(P[0], a1, 0); W(P[1], a2, 1); W(P[2], a3, 2); W(P[3], a4, 3); W(P[4], a5, 4); W(P[5], a6, 5); W(P[6], a7, 6); W(P[7], a8, 7); W(P[8], a9, 8); if (sv == null) { Run(); Busy = false; return Rd<TR>(); }
            try { Run(); return Rd<TR>(); } finally { Restore(sv); }
        }
    }
    [Unity.IL2CPP.CompilerServices.Il2CppSetOption(Unity.IL2CPP.CompilerServices.Option.NullChecks, false)]
    internal sealed unsafe class LamA10<T1, T2, T3, T4, T5, T6, T7, T8, T9, T10> : Lam
    {
        internal override System.Delegate Std() => new System.Action<T1, T2, T3, T4, T5, T6, T7, T8, T9, T10>(Invoke);
        public void Invoke(T1 a1, T2 a2, T3 a3, T4 a4, T5 a5, T6 a6, T7 a7, T8 a8, T9 a9, T10 a10)
        {
            if (Info.Disposed) ScriptProgram.ThrowDisposed();
            if (HostTier == 1 && (Envs == null || EnvsReady())) { W(P[0], a1, 0); W(P[1], a2, 1); W(P[2], a3, 2); W(P[3], a4, 3); W(P[4], a5, 4); W(P[5], a6, 5); W(P[6], a7, 6); W(P[7], a8, 7); W(P[8], a9, 8); W(P[9], a10, 9); Vm.Exec(Code, S, Refs, Pool, HostEntry); return; }
            if (HostTier == 2 && !Busy && (Envs == null || EnvsReady())) { W(P[0], a1, 0); W(P[1], a2, 1); W(P[2], a3, 2); W(P[3], a4, 3); W(P[4], a5, 4); W(P[5], a6, 5); W(P[6], a7, 6); W(P[7], a8, 7); W(P[8], a9, 8); W(P[9], a10, 9); RunLeaf(); return; }
            var sv = Busy ? Save() : null;
            Busy = true;
            W(P[0], a1, 0); W(P[1], a2, 1); W(P[2], a3, 2); W(P[3], a4, 3); W(P[4], a5, 4); W(P[5], a6, 5); W(P[6], a7, 6); W(P[7], a8, 7); W(P[8], a9, 8); W(P[9], a10, 9); if (sv == null) { Run(); Busy = false; return; }
            try { Run(); } finally { Restore(sv); }
        }
    }
    [Unity.IL2CPP.CompilerServices.Il2CppSetOption(Unity.IL2CPP.CompilerServices.Option.NullChecks, false)]
    internal sealed unsafe class LamF10<T1, T2, T3, T4, T5, T6, T7, T8, T9, T10, TR> : Lam
    {
        internal override System.Delegate Std() => new System.Func<T1, T2, T3, T4, T5, T6, T7, T8, T9, T10, TR>(Invoke);
        public TR Invoke(T1 a1, T2 a2, T3 a3, T4 a4, T5 a5, T6 a6, T7 a7, T8 a8, T9 a9, T10 a10)
        {
            if (Info.Disposed) ScriptProgram.ThrowDisposed();
            if (HostTier == 1 && (Envs == null || EnvsReady())) { W(P[0], a1, 0); W(P[1], a2, 1); W(P[2], a3, 2); W(P[3], a4, 3); W(P[4], a5, 4); W(P[5], a6, 5); W(P[6], a7, 6); W(P[7], a8, 7); W(P[8], a9, 8); W(P[9], a10, 9); Vm.Exec(Code, S, Refs, Pool, HostEntry); return Rd<TR>(); }
            if (HostTier == 2 && !Busy && (Envs == null || EnvsReady())) { W(P[0], a1, 0); W(P[1], a2, 1); W(P[2], a3, 2); W(P[3], a4, 3); W(P[4], a5, 4); W(P[5], a6, 5); W(P[6], a7, 6); W(P[7], a8, 7); W(P[8], a9, 8); W(P[9], a10, 9); RunLeaf(); return Rd<TR>(); }
            var sv = Busy ? Save() : null;
            Busy = true;
            W(P[0], a1, 0); W(P[1], a2, 1); W(P[2], a3, 2); W(P[3], a4, 3); W(P[4], a5, 4); W(P[5], a6, 5); W(P[6], a7, 6); W(P[7], a8, 7); W(P[8], a9, 8); W(P[9], a10, 9); if (sv == null) { Run(); Busy = false; return Rd<TR>(); }
            try { Run(); return Rd<TR>(); } finally { Restore(sv); }
        }
    }
    [Unity.IL2CPP.CompilerServices.Il2CppSetOption(Unity.IL2CPP.CompilerServices.Option.NullChecks, false)]
    internal sealed unsafe class LamA11<T1, T2, T3, T4, T5, T6, T7, T8, T9, T10, T11> : Lam
    {
        internal override System.Delegate Std() => new System.Action<T1, T2, T3, T4, T5, T6, T7, T8, T9, T10, T11>(Invoke);
        public void Invoke(T1 a1, T2 a2, T3 a3, T4 a4, T5 a5, T6 a6, T7 a7, T8 a8, T9 a9, T10 a10, T11 a11)
        {
            if (Info.Disposed) ScriptProgram.ThrowDisposed();
            if (HostTier == 1 && (Envs == null || EnvsReady())) { W(P[0], a1, 0); W(P[1], a2, 1); W(P[2], a3, 2); W(P[3], a4, 3); W(P[4], a5, 4); W(P[5], a6, 5); W(P[6], a7, 6); W(P[7], a8, 7); W(P[8], a9, 8); W(P[9], a10, 9); W(P[10], a11, 10); Vm.Exec(Code, S, Refs, Pool, HostEntry); return; }
            if (HostTier == 2 && !Busy && (Envs == null || EnvsReady())) { W(P[0], a1, 0); W(P[1], a2, 1); W(P[2], a3, 2); W(P[3], a4, 3); W(P[4], a5, 4); W(P[5], a6, 5); W(P[6], a7, 6); W(P[7], a8, 7); W(P[8], a9, 8); W(P[9], a10, 9); W(P[10], a11, 10); RunLeaf(); return; }
            var sv = Busy ? Save() : null;
            Busy = true;
            W(P[0], a1, 0); W(P[1], a2, 1); W(P[2], a3, 2); W(P[3], a4, 3); W(P[4], a5, 4); W(P[5], a6, 5); W(P[6], a7, 6); W(P[7], a8, 7); W(P[8], a9, 8); W(P[9], a10, 9); W(P[10], a11, 10); if (sv == null) { Run(); Busy = false; return; }
            try { Run(); } finally { Restore(sv); }
        }
    }
    [Unity.IL2CPP.CompilerServices.Il2CppSetOption(Unity.IL2CPP.CompilerServices.Option.NullChecks, false)]
    internal sealed unsafe class LamF11<T1, T2, T3, T4, T5, T6, T7, T8, T9, T10, T11, TR> : Lam
    {
        internal override System.Delegate Std() => new System.Func<T1, T2, T3, T4, T5, T6, T7, T8, T9, T10, T11, TR>(Invoke);
        public TR Invoke(T1 a1, T2 a2, T3 a3, T4 a4, T5 a5, T6 a6, T7 a7, T8 a8, T9 a9, T10 a10, T11 a11)
        {
            if (Info.Disposed) ScriptProgram.ThrowDisposed();
            if (HostTier == 1 && (Envs == null || EnvsReady())) { W(P[0], a1, 0); W(P[1], a2, 1); W(P[2], a3, 2); W(P[3], a4, 3); W(P[4], a5, 4); W(P[5], a6, 5); W(P[6], a7, 6); W(P[7], a8, 7); W(P[8], a9, 8); W(P[9], a10, 9); W(P[10], a11, 10); Vm.Exec(Code, S, Refs, Pool, HostEntry); return Rd<TR>(); }
            if (HostTier == 2 && !Busy && (Envs == null || EnvsReady())) { W(P[0], a1, 0); W(P[1], a2, 1); W(P[2], a3, 2); W(P[3], a4, 3); W(P[4], a5, 4); W(P[5], a6, 5); W(P[6], a7, 6); W(P[7], a8, 7); W(P[8], a9, 8); W(P[9], a10, 9); W(P[10], a11, 10); RunLeaf(); return Rd<TR>(); }
            var sv = Busy ? Save() : null;
            Busy = true;
            W(P[0], a1, 0); W(P[1], a2, 1); W(P[2], a3, 2); W(P[3], a4, 3); W(P[4], a5, 4); W(P[5], a6, 5); W(P[6], a7, 6); W(P[7], a8, 7); W(P[8], a9, 8); W(P[9], a10, 9); W(P[10], a11, 10); if (sv == null) { Run(); Busy = false; return Rd<TR>(); }
            try { Run(); return Rd<TR>(); } finally { Restore(sv); }
        }
    }
    [Unity.IL2CPP.CompilerServices.Il2CppSetOption(Unity.IL2CPP.CompilerServices.Option.NullChecks, false)]
    internal sealed unsafe class LamA12<T1, T2, T3, T4, T5, T6, T7, T8, T9, T10, T11, T12> : Lam
    {
        internal override System.Delegate Std() => new System.Action<T1, T2, T3, T4, T5, T6, T7, T8, T9, T10, T11, T12>(Invoke);
        public void Invoke(T1 a1, T2 a2, T3 a3, T4 a4, T5 a5, T6 a6, T7 a7, T8 a8, T9 a9, T10 a10, T11 a11, T12 a12)
        {
            if (Info.Disposed) ScriptProgram.ThrowDisposed();
            if (HostTier == 1 && (Envs == null || EnvsReady())) { W(P[0], a1, 0); W(P[1], a2, 1); W(P[2], a3, 2); W(P[3], a4, 3); W(P[4], a5, 4); W(P[5], a6, 5); W(P[6], a7, 6); W(P[7], a8, 7); W(P[8], a9, 8); W(P[9], a10, 9); W(P[10], a11, 10); W(P[11], a12, 11); Vm.Exec(Code, S, Refs, Pool, HostEntry); return; }
            if (HostTier == 2 && !Busy && (Envs == null || EnvsReady())) { W(P[0], a1, 0); W(P[1], a2, 1); W(P[2], a3, 2); W(P[3], a4, 3); W(P[4], a5, 4); W(P[5], a6, 5); W(P[6], a7, 6); W(P[7], a8, 7); W(P[8], a9, 8); W(P[9], a10, 9); W(P[10], a11, 10); W(P[11], a12, 11); RunLeaf(); return; }
            var sv = Busy ? Save() : null;
            Busy = true;
            W(P[0], a1, 0); W(P[1], a2, 1); W(P[2], a3, 2); W(P[3], a4, 3); W(P[4], a5, 4); W(P[5], a6, 5); W(P[6], a7, 6); W(P[7], a8, 7); W(P[8], a9, 8); W(P[9], a10, 9); W(P[10], a11, 10); W(P[11], a12, 11); if (sv == null) { Run(); Busy = false; return; }
            try { Run(); } finally { Restore(sv); }
        }
    }
    [Unity.IL2CPP.CompilerServices.Il2CppSetOption(Unity.IL2CPP.CompilerServices.Option.NullChecks, false)]
    internal sealed unsafe class LamF12<T1, T2, T3, T4, T5, T6, T7, T8, T9, T10, T11, T12, TR> : Lam
    {
        internal override System.Delegate Std() => new System.Func<T1, T2, T3, T4, T5, T6, T7, T8, T9, T10, T11, T12, TR>(Invoke);
        public TR Invoke(T1 a1, T2 a2, T3 a3, T4 a4, T5 a5, T6 a6, T7 a7, T8 a8, T9 a9, T10 a10, T11 a11, T12 a12)
        {
            if (Info.Disposed) ScriptProgram.ThrowDisposed();
            if (HostTier == 1 && (Envs == null || EnvsReady())) { W(P[0], a1, 0); W(P[1], a2, 1); W(P[2], a3, 2); W(P[3], a4, 3); W(P[4], a5, 4); W(P[5], a6, 5); W(P[6], a7, 6); W(P[7], a8, 7); W(P[8], a9, 8); W(P[9], a10, 9); W(P[10], a11, 10); W(P[11], a12, 11); Vm.Exec(Code, S, Refs, Pool, HostEntry); return Rd<TR>(); }
            if (HostTier == 2 && !Busy && (Envs == null || EnvsReady())) { W(P[0], a1, 0); W(P[1], a2, 1); W(P[2], a3, 2); W(P[3], a4, 3); W(P[4], a5, 4); W(P[5], a6, 5); W(P[6], a7, 6); W(P[7], a8, 7); W(P[8], a9, 8); W(P[9], a10, 9); W(P[10], a11, 10); W(P[11], a12, 11); RunLeaf(); return Rd<TR>(); }
            var sv = Busy ? Save() : null;
            Busy = true;
            W(P[0], a1, 0); W(P[1], a2, 1); W(P[2], a3, 2); W(P[3], a4, 3); W(P[4], a5, 4); W(P[5], a6, 5); W(P[6], a7, 6); W(P[7], a8, 7); W(P[8], a9, 8); W(P[9], a10, 9); W(P[10], a11, 10); W(P[11], a12, 11); if (sv == null) { Run(); Busy = false; return Rd<TR>(); }
            try { Run(); return Rd<TR>(); } finally { Restore(sv); }
        }
    }
    internal static class LamShapes
    {
        public static readonly Type[] A = { typeof(LamA0), typeof(LamA1<>), typeof(LamA2<,>), typeof(LamA3<,,>), typeof(LamA4<,,,>), typeof(LamA5<,,,,>), typeof(LamA6<,,,,,>), typeof(LamA7<,,,,,,>), typeof(LamA8<,,,,,,,>), typeof(LamA9<,,,,,,,,>), typeof(LamA10<,,,,,,,,,>), typeof(LamA11<,,,,,,,,,,>), typeof(LamA12<,,,,,,,,,,,>) };
        public static readonly Type[] F = { typeof(LamF0<>), typeof(LamF1<,>), typeof(LamF2<,,>), typeof(LamF3<,,,>), typeof(LamF4<,,,,>), typeof(LamF5<,,,,,>), typeof(LamF6<,,,,,,>), typeof(LamF7<,,,,,,,>), typeof(LamF8<,,,,,,,,>), typeof(LamF9<,,,,,,,,,>), typeof(LamF10<,,,,,,,,,,>), typeof(LamF11<,,,,,,,,,,,>), typeof(LamF12<,,,,,,,,,,,,>) };
    }

    public static partial class AotHint
    {
        /// <summary>Pre-compiles the lambda target for a delegate (T1, ...) -> TR on IL2CPP (else it runs as fully-shared generic code).</summary>
        public static void LambdaF0<TR>() { if (Never) new LamF0<TR>().Invoke(); }
        public static void LambdaF4<T1, T2, T3, T4, TR>() { if (Never) new LamF4<T1, T2, T3, T4, TR>().Invoke(default!, default!, default!, default!); }
        public static void LambdaA3<T1, T2, T3>() { if (Never) new LamA3<T1, T2, T3>().Invoke(default!, default!, default!); }
        public static void LambdaA4<T1, T2, T3, T4>() { if (Never) new LamA4<T1, T2, T3, T4>().Invoke(default!, default!, default!, default!); }
        public static void LambdaF1<T1, TR>() { if (Never) new LamF1<T1, TR>().Invoke(default!); }
        public static void LambdaF2<T1, T2, TR>() { if (Never) new LamF2<T1, T2, TR>().Invoke(default!, default!); }
        public static void LambdaF3<T1, T2, T3, TR>() { if (Never) new LamF3<T1, T2, T3, TR>().Invoke(default!, default!, default!); }
        public static void LambdaA1<T1>() { if (Never) new LamA1<T1>().Invoke(default!); }
        public static void LambdaA2<T1, T2>() { if (Never) new LamA2<T1, T2>().Invoke(default!, default!); }
    }
}
#endif
