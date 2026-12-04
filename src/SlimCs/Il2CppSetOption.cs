// Recognized by IL2CPP by name; defining it here keeps the runtime free of Unity references.
#if !SLIMCS // IL2CPP only: not read by SlimCs itself
namespace Unity.IL2CPP.CompilerServices
{
    internal enum Option { NullChecks = 1, ArrayBoundsChecks = 2, DivideByZeroChecks = 3 }

    /// <summary>IL2CPP runs the type's static constructor when the module loads: no class-initialization check in the functions
    /// that use it (the same name as Unity's Il2CppEagerStaticClassConstructionAttribute; IL2CPP finds it by name).</summary>
    [System.AttributeUsage(System.AttributeTargets.Class | System.AttributeTargets.Struct)]
    internal sealed class Il2CppEagerStaticClassConstructionAttribute : System.Attribute { }

    [System.AttributeUsage(System.AttributeTargets.Class | System.AttributeTargets.Struct | System.AttributeTargets.Method | System.AttributeTargets.Property, Inherited = false, AllowMultiple = true)]
    internal sealed class Il2CppSetOptionAttribute : System.Attribute
    {
        public Option Option { get; }
        public object Value { get; }
        public Il2CppSetOptionAttribute(Option option, object value) { Option = option; Value = value; }
    }
}
#endif

#if !SLIMCS // the VM helpers: not read by SlimCs itself (a script compiler uses the host's)
namespace SlimCs
{
    // Kept out of Vm.Exec so it has no string literals (avoids IL2CPP's per-call metadata init check).
    // Not in VmHelpers: a static field there puts a class-initialization check into every VmHelpers method on IL2CPP
    // (CallFunction / ReturnSlow, docs/PERF_NOTES.md). Eager: the cache's own methods have none either.
    [Unity.IL2CPP.CompilerServices.Il2CppEagerStaticClassConstruction]
    internal static class SmallStrings
    {
        // strings of -128..255 and of chars 0..255, made once (a string is only told apart from an equal one by ReferenceEquals)
        // read once here: CultureInfo.InvariantCulture is a class-initialization check at every use on IL2CPP
        static readonly System.Globalization.CultureInfo Inv = System.Globalization.CultureInfo.InvariantCulture;
        public static string LongToString(long v) => v.ToString(Inv);
        public static string FloatToString(float v) => v.ToString(Inv);
        public static string DoubleToString(double v) => v.ToString(Inv);
        static readonly string?[] SmallInts = new string?[384];
        static readonly string?[] SmallChars = new string?[256];

        public static string IntToString(int v)
        {
            uint i = (uint)(v + 128);
            if (i < 384u) return SmallInts[i] ??= v.ToString(Inv);
            return v.ToString(Inv);
        }

        public static string CharToString(int c)
        {
            if ((uint)c < 256u) return SmallChars[c] ??= ((char)c).ToString();
            return ((char)c).ToString();
        }
    }

    internal static class VmHelpers
    {
        public static string BoolToString(int v) => v != 0 ? "True" : "False";

        /// <summary>
        /// A conversion in a `checked` context (Op.ChkConv): code = from TypeCode * 32 + to TypeCode. Slots hold types up to 32
        /// bits as an int (sign / zero extended), long / ulong / double in 8 bytes, float in 4. OverflowException when the
        /// value does not fit (NaN too), like C#.
        /// </summary>
        public static unsafe void ChkConv(byte* s, int dst, int src, int code)
        {
            var from = (System.TypeCode)(code >> 5); var to = (System.TypeCode)(code & 31);
            byte* a = s + src, d = s + dst;
            switch (from)
            {
                case System.TypeCode.Single: case System.TypeCode.Double:
                {
                    double v = from == System.TypeCode.Single ? *(float*)a : *(double*)a;
                    v = System.Math.Truncate(v);
                    switch (to)
                    {
                        case System.TypeCode.UInt64: if (!(v > -1.0 && v < 18446744073709551616.0)) throw new System.OverflowException(); *(ulong*)d = (ulong)v; return;
                        case System.TypeCode.Int64: if (!(v >= -9223372036854775808.0 && v < 9223372036854775808.0)) throw new System.OverflowException(); *(long*)d = (long)v; return;
                        default: if (!(v >= -9223372036854775808.0 && v < 9223372036854775808.0)) throw new System.OverflowException(); Store(d, to, (long)v); return;
                    }
                }
                case System.TypeCode.UInt64:
                {
                    ulong v = *(ulong*)a;
                    if (to == System.TypeCode.UInt64) { *(ulong*)d = v; return; }
                    if (v > long.MaxValue) throw new System.OverflowException();
                    Store(d, to, (long)v);
                    return;
                }
                case System.TypeCode.Int64: Store(d, to, *(long*)a); return;
                case System.TypeCode.UInt32: Store(d, to, *(uint*)a); return;
                default: Store(d, to, *(int*)a); return;
            }
        }

        static unsafe void Store(byte* d, System.TypeCode to, long v)
        {
            switch (to)
            {
                case System.TypeCode.SByte: *(int*)d = checked((sbyte)v); return;
                case System.TypeCode.Byte: *(int*)d = checked((byte)v); return;
                case System.TypeCode.Int16: *(int*)d = checked((short)v); return;
                case System.TypeCode.UInt16: *(int*)d = checked((ushort)v); return;
                case System.TypeCode.Char: *(int*)d = checked((char)v); return;
                case System.TypeCode.Int32: *(int*)d = checked((int)v); return;
                case System.TypeCode.UInt32: *(uint*)d = checked((uint)v); return;
                case System.TypeCode.Int64: *(long*)d = v; return;
                case System.TypeCode.UInt64: *(ulong*)d = checked((ulong)v); return;
                case System.TypeCode.Single: *(float*)d = v; return;
                default: *(double*)d = v; return;
            }
        }

        // the VM runs without IL2CPP null/bounds checks: arrays are checked explicitly
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
        public static byte[] Arr(object? o) => o != null ? System.Runtime.CompilerServices.Unsafe.As<byte[]>(o) : throw new System.NullReferenceException();
        [System.Diagnostics.CodeAnalysis.DoesNotReturn]
        /// <summary>A failed index: leaves the instruction's offset in the frame header (for the error's position) and throws.</summary>
        public static unsafe void ThrowIndex(object? a, byte* s, int at) { *(int*)(s - 24) = at; ThrowIndex(a); }
        /// <summary>A member of null: leaves the instruction's offset in the frame header (for the error's position) and throws.</summary>
        public static unsafe void ThrowNull(byte* s, int at) { *(int*)(s - 24) = at; throw new System.NullReferenceException(); }
        public static unsafe void ThrowListIndex(byte* s, int at) { *(int*)(s - 24) = at; throw new System.ArgumentOutOfRangeException("index"); }
        public static unsafe void ThrowSpanRange(byte* s, int at) { *(int*)(s - 24) = at; throw new System.ArgumentOutOfRangeException("start"); }
        public static unsafe void ThrowSpanIndex(byte* s, int at) { *(int*)(s - 24) = at; throw new System.IndexOutOfRangeException(); }
        public static void ThrowIndex(object? a) => throw (a == null ? new System.NullReferenceException() : (System.Exception)new System.IndexOutOfRangeException());
        public static void SetMethod(object? type, int index, object? d) => ((ScriptType)type!).Methods[index] = (System.Delegate?)d;
        public static object? CastRef(object? o, System.Type t) => o == null || t.IsInstanceOfType(o) ? o : throw new System.InvalidCastException();
        public static void Throw(object? e) => throw (e as System.Exception ?? new System.NullReferenceException());
        public static void Rethrow(object? e) => System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture((System.Exception)(e is ScriptObject so ? so.OwnRelay() : e)!).Throw(); // (catch (ScriptError e): its relay)

        /// <summary>
        /// An exception in ExecEh at code offset ip: the handler of the function running there (the callee of the newest call
        /// made in this loop, else the loop's own code), else that call is dropped and its caller is searched at the call site.
        /// Returns where to continue (the exception stored), or -1: none in this loop (the calls above baseH stay for Unwind).
        /// </summary>
        public static int HandleEh(EhEntry[] eh, int entry, int ip, System.Exception ex, object?[] refs, object?[] pool, int baseH)
        {
            var f = System.Runtime.CompilerServices.Unsafe.As<Frame>(refs[refs.Length - 1]!);
            // a host method called by reflection (a struct receiver, an awaiter's GetResult) wraps what it threw
            while (ex is System.Reflection.TargetInvocationException && ex.InnerException != null) ex = ex.InnerException;
            while (true)
            {
                bool inCall = f.StackOffset > baseH;
                int owner = inCall ? f.TopEntry(pool) : entry;
                int h = FindHandler(eh, owner, ip, ex);
                if (f.Program.Loops != null) LoopCleanup.Run(f.Program, refs, pool, owner, ip, h >= 0 ? eh[h].Handler : -1);
                if (h >= 0) { refs[eh[h].ExRef] = eh[h].CatchType is ScriptClassType ? ScriptRelays.Unwrap(ex) : ex; return eh[h].Handler; } // (catch (ScriptError e): the script object)
                if (!inCall) return -1;
                ip = f.PopOne() - 1; // inside the call instruction of the caller
            }
        }

        /// <summary>Innermost handler of the code body starting at `owner` that covers ip and accepts ex; -1 if none.</summary>
        public static int FindHandler(EhEntry[] eh, int owner, int ip, System.Exception ex)
        {
            for (int i = 0; i < eh.Length; i++)
            {
                var e = eh[i];
                if (e.Owner == owner && ip >= e.Start && ip < e.End && (e.CatchType == null || e.CatchType.IsInstanceOfType(ex))) return i;
            }
            return -1;
        }

        // == / != of two Nullable<T> of the same T (null, or a boxed T)
        public static bool BoxEquals(object? a, object? b) => Equals(a, b);
        public static bool BoxNotEquals(object? a, object? b) => !Equals(a, b);

        /// <summary>The text of a value in a string concatenation: numbers and dates do not follow the device's culture.</summary>
        public static string? ToStr(object? o) =>
            o is string s ? s : o is System.IFormattable f ? f.ToString(null, System.Globalization.CultureInfo.InvariantCulture) : o?.ToString();

        public static void ThrowSteps(int max, int pos)
        {
            var e = new System.InvalidOperationException(System.FormattableString.Invariant($"ループの繰り返しが上限 (MaxSteps = {max}) を超えました"));
            throw new SlimCsException("InvalidOperationException: " + e.Message, 0, 0, pos, e);
        }

        public static unsafe void Unbox(object? o, System.Type t, byte* s, object?[] refs, int op)
        {
            if (o == null) throw new System.NullReferenceException();
            if (o.GetType() != t) throw new System.InvalidCastException($"cannot cast {o.GetType().Name} to {t.Name}");
            Interop.Write(t, o, s, refs, op);
        }

        // value kinds of CallL operands: 0 none, 1 four bytes, 2 eight bytes, 3 reference, 16 + n: a struct of n bytes
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
        static unsafe void CopyKind(int kind, byte* s, object?[] refs, int dst, int src)
        {
            if (kind == 1) *(int*)(s + dst) = *(int*)(s + src);
            else if (kind == 2) *(long*)(s + dst) = *(long*)(s + src);
            else if (kind == 3) refs[dst] = refs[src];
            else System.Runtime.CompilerServices.Unsafe.CopyBlockUnaligned(s + dst, s + src, (uint)(kind - 16));
        }

        /// <summary>
        /// Runs a lambda's code in a VM loop of its own (a call from C#, or a call inside a script that uses try).
        /// The record pushed here makes the lambda's RetL leave the loop.
        /// </summary>
        public static unsafe void RunNested(LambdaInfo info, int* code, byte* s, object?[] refs, object?[] pool)
        {
            var f = System.Runtime.CompilerServices.Unsafe.As<Frame>(refs[refs.Length - 1]!);
            int height = f.StackOffset;
            f.PushHost();
            try { if (info.Eh == null) Vm.Exec(code, s, refs, pool, info.Entry); else Vm.ExecEh(code, s, refs, pool, info.Entry, info.Eh); }
            catch { f.DisposeLoops(*(int*)(s - 24), height + 2, info.Entry, pool); f.Unwind(height); throw; }
        }

        /// <summary>A scope instance starts: the Env of the one before it (if a delegate took it) keeps its variables' last values.</summary>
        public static unsafe void EnvClose(byte* s, object?[] refs, int slot)
        {
            if (refs[slot] is Env e) { if (!e.Closed) e.Close(s, refs); refs[slot] = null; }
        }

        /// <summary>An iterator function was called: the iterator, with the function's region as the call left it (its parameters).</summary>
        public static unsafe void MkIter(byte* s, object?[] refs, object?[] pool, int dst, int info, int itSlot)
        {
            var li = (LambdaInfo)pool[info]!;
            var f = System.Runtime.CompilerServices.Unsafe.As<Frame>(refs[refs.Length - 1]!);
            refs[dst] = ScriptIter.Make(li, f.Program._codePtr, s, refs, pool, itSlot);
        }

        public static unsafe void IterYield(byte* s, object?[] refs, int itSlot, int value, int resume) =>
            System.Runtime.CompilerServices.Unsafe.As<ScriptIter>(refs[itSlot]!).Yield(s, refs, value, resume);

        public static void IterEnd(object?[] refs, int itSlot) => System.Runtime.CompilerServices.Unsafe.As<ScriptIter>(refs[itSlot]!).End();

        /// <summary>An async function was called: its state runs the body to the first await that stops; dst gets the Task.</summary>
        public static unsafe void MkAsync(byte* s, object?[] refs, object?[] pool, int dst, int info, int itSlot, int contSlot)
        {
            var li = (LambdaInfo)pool[info]!;
            var f = System.Runtime.CompilerServices.Unsafe.As<Frame>(refs[refs.Length - 1]!);
            var a = ScriptAsync.Start(li, f.Program._codePtr, s, refs, pool, itSlot, contSlot);
            a.WriteTask(s, refs, dst);
        }

        public static void AsyncAwaitB(object?[] refs, object?[] pool, int itSlot, int awaiter, int site, int resume) =>
            System.Runtime.CompilerServices.Unsafe.As<ScriptAsync>(refs[itSlot]!).AwaitB(awaiter, (AwaitSite)pool[site]!, resume);

        public static void AsyncAwait(object?[] refs, int itSlot, int resume) => System.Runtime.CompilerServices.Unsafe.As<ScriptAsync>(refs[itSlot]!).Await(resume);

        public static unsafe void AsyncDone(byte* s, object?[] refs, int itSlot, int slot)
        {
            var a = System.Runtime.CompilerServices.Unsafe.As<ScriptAsync>(refs[itSlot]!);
            a.SetResult(s, refs, slot);
            a.End();
        }

        /// <summary>A function / lambda body starts: closes the Envs of its scopes (EnvSlots of the LambdaInfo at pool[info]).</summary>
        public static unsafe void EnvCloseFn(byte* s, object?[] refs, object?[] pool, int info)
        {
            var slots = ((LambdaInfo)pool[info]!).EnvSlots;
            if (slots != null) foreach (int slot in slots) EnvClose(s, refs, slot);
        }

        /// <summary>A delegate bound to the running instances of the scopes it captures (made again when one of them changed).</summary>
        public static unsafe void MkClosure(byte* s, object?[] refs, object?[] pool, int dst, int info, int cache)
        {
            var li = (LambdaInfo)pool[info]!;
            var ls = li.Envs!;
            var lam = (refs[cache] as System.Delegate)?.Target as Lam;
            bool same = lam != null;
            for (int i = 0; i < ls.Length; i++)
            {
                var e = refs[ls[i].EnvSlot] as Env;
                if (e == null) refs[ls[i].EnvSlot] = e = new Env(ls[i]);
                else if (e.Closed) e.Open(s, refs);
                if (same && !ReferenceEquals(lam!.Env(i), e)) same = false;
            }
            if (!same)
            {
                var f = System.Runtime.CompilerServices.Unsafe.As<Frame>(refs[refs.Length - 1]!);
                var d = li.Create(f.Program._codePtr, s, refs, pool);
                lam = (Lam)d.Target!;
                if (ls.Length == 1) lam.Envs = refs[ls[0].EnvSlot];
                else
                {
                    var es = new Env[ls.Length];
                    for (int i = 0; i < ls.Length; i++) es[i] = (Env)refs[ls[i].EnvSlot]!;
                    lam.Envs = es;
                }
                refs[cache] = d;
            }
            refs[dst] = refs[cache];
        }

        /// <summary>An exception left a lambda's light copy (tier 2: no call records): its foreach loops' enumerators.</summary>
        public static unsafe void LightFailed(LambdaInfo info, byte* s, object?[] refs, object?[] pool)
        {
            var f = System.Runtime.CompilerServices.Unsafe.As<Frame>(refs[refs.Length - 1]!);
            f.DisposeLoops(*(int*)(s - 24), f.StackOffset, info.Entry, pool);
        }

        /// <summary>
        /// CallL: a call of a delegate value. When it is a lambda of this frame, the call is made inside the VM loop (see Enter);
        /// any other delegate (a host delegate, a lambda of another frame): the address of the regular call instruction that follows.
        /// Operands: skipTo deleg dstKind dst n (kind src)*n
        /// </summary>
        [Unity.IL2CPP.CompilerServices.Il2CppSetOption(Unity.IL2CPP.CompilerServices.Option.NullChecks, false)]
        [Unity.IL2CPP.CompilerServices.Il2CppSetOption(Unity.IL2CPP.CompilerServices.Option.ArrayBoundsChecks, false)]
        public static unsafe int* CallLambda(int* ip, byte* s, object?[] refs, object?[] pool, int* code)
        {
            int n = ip[5];
            int* a = ip + 6;
            var d = refs[ip[2]] as System.Delegate;
            var lam = d?.Target as Lam;
            if (lam == null || lam.S != s || !ReferenceEquals(lam.Self, d)) return a + 2 * n;
            if (lam.Envs != null && !lam.EnvsReady()) return a + 2 * n; // another scope instance's closure: Lam.RunSwapped
            var info = lam.Info;
            // light path (Compiler.HostCopy): run the Ret-terminated copy in a nested loop; no call record, no RetF slow return
            if (info.HostTier != 0 && *(int*)(s + info.BusySlot) == 0) { CallLight(info, ip[3], ip[4], a, n, s, refs, pool, code); return code + ip[1]; }
            return Enter(info, ip[1], ip[3], ip[4], a, n, s, refs, pool, code);
        }

        [Unity.IL2CPP.CompilerServices.Il2CppSetOption(Unity.IL2CPP.CompilerServices.Option.NullChecks, false)]
        [Unity.IL2CPP.CompilerServices.Il2CppSetOption(Unity.IL2CPP.CompilerServices.Option.ArrayBoundsChecks, false)]
        static unsafe void CallLight(LambdaInfo info, int kind, int dst, int* a, int n, byte* s, object?[] refs, object?[] pool, int* code)
        {
            var p = info.ParamSlots;
            for (int i = 0; i < n; i++) CopyKind(a[2 * i], s, refs, p[i], a[2 * i + 1]);
            if (info.HostTier == 1) Vm.Exec(code, s, refs, pool, info.HostEntry); // pure: cannot be entered again while it runs
            else
            {
                int* busy = (int*)(s + info.BusySlot);
                *busy = 1;
                try { Vm.Exec(code, s, refs, pool, info.HostEntry); }
                catch { *busy = 0; LightFailed(info, s, refs, pool); throw; }
                *busy = 0;
            }
            if (kind != 0) CopyKind(kind, s, refs, dst, info.ResultSlot);
        }

        /// <summary>CallF: a call of a declared function (the callee is in the pool). Operands: info dstKind dst n (kind src)*n</summary>
        [Unity.IL2CPP.CompilerServices.Il2CppSetOption(Unity.IL2CPP.CompilerServices.Option.NullChecks, false)]
        [Unity.IL2CPP.CompilerServices.Il2CppSetOption(Unity.IL2CPP.CompilerServices.Option.ArrayBoundsChecks, false)]
        public static unsafe int* CallFunction(int* ip, byte* s, object?[] refs, object?[] pool, int* code)
        {
            int n = ip[4];
            int* live = ip + 5 + 2 * n; // the ends of the region's value bytes / references in use at the call (-1: all)
            var info = System.Runtime.CompilerServices.Unsafe.As<LambdaInfo>(pool[ip[1]]!);
            return Enter(info, (int)(ip - code) + 7 + 2 * n, ip[2], ip[3], ip + 5, n, s, refs, pool, code, live[0] < 0 ? -1 : live[0] - info.ValBase, live[1] < 0 ? -1 : live[1] - info.RefBase);
        }

        /// <summary>
        /// Copies the arguments into the lambda's parameter slots, records where to continue (code offset ret) and where the
        /// result goes on the frame's call stack, and returns the lambda's entry: the VM loop goes on there and the lambda's
        /// RetL comes back (no nested loop).
        /// </summary>
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
        static unsafe int* Enter(LambdaInfo info, int ret, int kind, int dst, int* a, int n, byte* s, object?[] refs, object?[] pool, int* code, int vlen = -1, int rlen = -1)
        {
            LamSaved? sv = null;
            int* busy = (int*)(s + info.BusySlot);
            if (*busy != 0) { sv = vlen < 0 ? info.Save(s, refs) : info.Save(s, refs, vlen, rlen); CopyArgsSaved(info, sv, a, n, s, refs); }
            else
            {
                var p = info.ParamSlots;
                for (int i = 0; i < n; i++) CopyKind(a[2 * i], s, refs, p[i], a[2 * i + 1]);
                *busy = 1;
            }
            System.Runtime.CompilerServices.Unsafe.As<Frame>(refs[refs.Length - 1]!).PushSlow(info, ret, kind, dst, sv);
            return code + info.Entry;
        }

        /// <summary>
        /// RetF with tag >= 0: null when the lambda was invoked from outside the VM loop (tag 0); else finishes the call
        /// recorded at tag - 1 (result, busy mark or the saved region) and returns the address to continue at.
        /// </summary>
        [Unity.IL2CPP.CompilerServices.Il2CppSetOption(Unity.IL2CPP.CompilerServices.Option.NullChecks, false)]
        [Unity.IL2CPP.CompilerServices.Il2CppSetOption(Unity.IL2CPP.CompilerServices.Option.ArrayBoundsChecks, false)]
        public static unsafe int* ReturnSlow(int tag, int ret, byte* s, object?[] refs, int* code)
        {
            if (tag == 0) return null;
            var f = System.Runtime.CompilerServices.Unsafe.As<Frame>(refs[refs.Length - 1]!);
            ref var c = ref f.Calls[tag - 1];
            f.Depth = tag - 1;
            // c.Info / c.Sv are left as they are: the next PushSlow at this depth sets them (a reference store costs a GC
            // write barrier call on IL2CPP with the incremental GC)
            var info = c.Info;
            if (c.Sv == null)
            {
                *(int*)(s + info.BusySlot) = 0;
                if (c.Kind != 0) CopyKind(c.Kind, s, refs, c.Dst, info.ResultSlot);
            }
            else if (c.Kind <= 2 || c.Kind == 3 || c.Kind - 16 <= 16)
            {
                // recursive call, result of at most 16 bytes: kept in locals across the restore (no extra call)
                var sv = c.Sv;
                int rk = c.Kind, rs = info.ResultSlot;
                object? rref = rk == 3 ? refs[rs] : null;
                Abi.B16 r = default;
                long r0 = 0;
                if (rk == 1) r0 = *(int*)(s + rs);
                else if (rk == 2) r0 = *(long*)(s + rs);
                else if (rk > 3) System.Runtime.CompilerServices.Unsafe.CopyBlockUnaligned(&r, s + rs, (uint)(rk - 16));
                info.Restore(sv, s, refs);
                if (rk == 1) *(int*)(s + c.Dst) = (int)r0;
                else if (rk == 2) *(long*)(s + c.Dst) = r0;
                else if (rk == 3) System.Runtime.CompilerServices.Unsafe.As<RefSlot[]>(refs)[c.Dst].V = rref;
                else if (rk > 3) System.Runtime.CompilerServices.Unsafe.CopyBlockUnaligned(s + c.Dst, &r, (uint)(rk - 16));
            }
            else ReturnRecursive(info, ref c, s, refs);
            return code + ret;
        }

        /// <summary>Return of a recursive call: the result is read, the caller's region put back, then the result written.</summary>
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        static unsafe void ReturnRecursive(LambdaInfo info, ref CallRec c, byte* s, object?[] refs)
        {
            var sv = c.Sv!;
            int rk = c.Kind;
            int size = rk == 0 || rk == 3 ? 0 : rk == 1 ? 4 : rk == 2 ? 8 : rk - 16;
            object? rref = rk == 3 ? refs[info.ResultSlot] : null;
            byte* rval = stackalloc byte[size + 8];
            if (size > 0) System.Runtime.CompilerServices.Unsafe.CopyBlockUnaligned(rval, s + info.ResultSlot, (uint)size);
            info.Restore(sv, s, refs);
            if (rk == 3) refs[c.Dst] = rref;
            else if (size > 0) System.Runtime.CompilerServices.Unsafe.CopyBlockUnaligned(s + c.Dst, rval, (uint)size);
        }

        /// <summary>
        /// Arguments of a recursive call. They may be the lambda's own slots (its parameters, locals, temps): those are read
        /// from the saved copy, since writing one parameter must not change an argument read after it.
        /// </summary>
        static unsafe void CopyArgsSaved(LambdaInfo info, LamSaved sv, int* a, int n, byte* s, object?[] refs)
        {
            var p = info.ParamSlots;
            fixed (byte* saved = sv.V)
                for (int i = 0; i < n; i++)
                {
                    int kind = a[2 * i], src = a[2 * i + 1];
                    if (kind == 3) System.Runtime.CompilerServices.Unsafe.As<RefSlot[]>(refs)[p[i]].V = src >= info.RefBase && src < info.RefBase + info.RefSize ? sv.R[src - info.RefBase] : refs[src];
                    else
                    {
                        byte* from = src >= info.ValBase && src < info.ValBase + info.ValSize ? saved + (src - info.ValBase) : s + src;
                        if (kind == 1) *(int*)(s + p[i]) = *(int*)from;
                        else if (kind == 2) *(long*)(s + p[i]) = *(long*)from;
                        else System.Runtime.CompilerServices.Unsafe.CopyBlockUnaligned(s + p[i], from, (uint)(kind - 16));
                    }
                }
        }

        public static void BadOpcode(int op) => throw new System.InvalidOperationException("bad opcode " + op);
    }
}

namespace SlimCs
{
    /// <summary>One reference slot. Stores go through RefSlot[] instead of object?[] (no array covariance check on IL2CPP).</summary>
    internal struct RefSlot { public object? V; }
}
#endif
