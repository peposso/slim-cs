using System;
using System.Collections.Generic;

namespace SlimCs
{
    /// <summary>
    /// Lambdas passed to delegate-typed parameters. The body is compiled inline (jumped over) and runs on the
    /// enclosing frame: captured locals are just their slots (by reference). Each lambda's own slots (parameters,
    /// locals, temps, result, delegate cache) form a region above the enclosing code's slots, so a delegate that
    /// runs later (or during a call from the enclosing code) never clobbers live values.
    /// </summary>
    internal sealed partial class Compiler
    {
        /// <summary>A lambda assigned / returned / used to initialize a delegate-typed target takes that type.</summary>
        /// <summary>
        /// obj.M (a script class's method, not called) where a delegate is expected: `(p0, ..) =&gt; obj.M(p0, ..)` with the
        /// delegate's parameter types (else e itself). obj is evaluated when the delegate is called.
        /// </summary>
        Expr ScriptMethodGroup(Expr e, Type target)
        {
            if (!(e is MemberExpr m) || e.Type != null || !typeof(Delegate).IsAssignableFrom(target) || target == typeof(Delegate) || target == typeof(MulticastDelegate) || target.ContainsGenericParameters) return e;
            Type tt;
            try { tt = Bind(m.Target); } catch (SlimCsException) { return e; }
            if (!(tt is ScriptClassType sct) || sct.Class.MethodOwner(m.Name) == null || sct.Class.Fields.ContainsKey(m.Name) || sct.Class.Props.ContainsKey(m.Name)) return e;
            var inv = InvokeOf(target);
            if (inv == null) return e;
            var ps = Params(inv);
            var lam = new LambdaExpr { Pos = e.Pos, DelegateType = target };
            var call = new CallExpr { Pos = e.Pos, Callee = new MemberExpr { Pos = e.Pos, Target = m.Target, Name = m.Name } };
            for (int i = 0; i < ps.Length; i++)
            {
                var pn = "$mg" + _hidden++;
                lam.Params.Add((pn, null, ps[i].ParameterType, e.Pos));
                call.Args.Add(new NameExpr { Pos = e.Pos, Name = pn });
            }
            lam.Body = call;
            return lam;
        }

        static void TargetLambda(Expr e, Type target)
        {
            if (e is TupleExpr te && te.Type == null && ScriptTypes.IsTuple(target))
            {
                // (0, 0) where a (long, int) is expected: each element as the target's (the binder then sees a (long, int))
                var ta = target.GetGenericArguments();
                if (ta.Length == te.Elems.Count)
                    for (int i = 0; i < ta.Length; i++)
                    {
                        TargetLambda(te.Elems[i], ta[i]);
                        if (te.Elems[i] is LitExpr { Value: { } } lit && lit.Type != ta[i] && IsNumeric(lit.Type!) && IsNumeric(ta[i])) { lit.Value = ConvertConst(lit.Value, ta[i]); lit.Type = ta[i]; }
                        else if (te.Elems[i] is LitExpr { Value: null } nl && !ta[i].IsValueType) nl.Type = ta[i]; // a null there: of the element's type
                    }
                return;
            }
            if (!(e is LambdaExpr lam) || lam.DelegateType != null) return;
            if (!LambdaFits(lam, target)) throw new SlimCsException($"ラムダが {target.Name} に合いません", lam.Pos);
            lam.DelegateType = target;
        }

        static bool LambdaFits(LambdaExpr lam, Type param)
        {
            if (!typeof(Delegate).IsAssignableFrom(param) || param == typeof(Delegate) || param == typeof(MulticastDelegate) || param.ContainsGenericParameters) return false;
            var inv = InvokeOf(param);
            if (inv == null) return false;
            var ps = Params(inv);
            if (ps.Length != lam.Params.Count || ps.Length > 4) return false;
            if (inv.ReturnType != TVoid && !IsSupported(inv.ReturnType)) return false;
            for (int i = 0; i < ps.Length; i++)
            {
                var pt = ps[i].ParameterType;
                if (pt.IsByRef || !IsSupported(pt)) return false;
                if (lam.Params[i].Type != null && lam.Params[i].Type != pt) return false;
            }
            if (lam.IsAsync)
            {
                // void / Task / Task<T> only; a block that returns a value: Task<T>, one that does not: Task / void (an `=> e` body: either)
                var r = inv.ReturnType;
                bool generic = r.IsGenericType && r.GetGenericTypeDefinition() == typeof(System.Threading.Tasks.Task<>);
                if (r != TVoid && r != typeof(System.Threading.Tasks.Task) && !generic)
                {
                    // a type with an AsyncMethodBuilder (ValueTask<T>, UniTask, ...): a value when its SetResult takes one
                    if (!(BuilderOf(r) is { } b)) return false;
                    generic = b.Result != TVoid;
                }
                if (lam.Block != null && AsyncReturnsValue(lam.Block) != generic) return false;
            }
            return true;
        }

        /// <summary>The block has `return value;` (not in a lambda or local function inside it).</summary>
        static bool AsyncReturnsValue(Stmt block)
        {
            bool found = false;
            void Look(object? n)
            {
                if (found || n == null) return;
                switch (n)
                {
                    case ReturnStmt { Value: { } }: found = true; return;
                    case LambdaExpr _: case FuncDeclStmt _: return;
                    case BlockStmt b: foreach (var s in b.Body) Look(s); return;
                    case IfStmt i: Look(i.Then); Look(i.Else); return;
                    case WhileStmt w: Look(w.Body); return;
                    case ForStmt f: Look(f.Body); return;
                    case ForeachStmt fe: Look(fe.Body); return;
                    case TryStmt t: Look(t.Try); foreach (var c in t.Catches) Look(c.Body); Look(t.Finally); return;
                    case SwitchStmt sw: foreach (var sec in sw.Sections) foreach (var x in sec.Body) Look(x); return;
                }
            }
            Look(block);
            return found;
        }

        static bool LambdaParamsTyped(LambdaExpr lam)
        {
            foreach (var p in lam.Params) if (p.Type == null && p.TypeName == null) return false;
            return true;
        }

        /// <summary>
        /// The delegate type of a lambda nothing gives a type to (var f = () => 1;): Func / Action of its parameter types
        /// (written, or learned from the first call) and the type its body returns.
        /// </summary>
        Type NaturalLambdaType(LambdaExpr lam)
        {
            int n = lam.Params.Count;
            if (n >= FuncTypes.Length) throw new SlimCsException($"ラムダの引数は {FuncTypes.Length - 1} 個までです", lam.Pos);
            Type[] types;
            if (LambdaParamsTyped(lam))
            {
                types = new Type[n];
                for (int i = 0; i < n; i++) types[i] = lam.Params[i].Type ?? ResolveTypeOrThrow(lam.Params[i].TypeName!, lam.Params[i].Pos);
            }
            else if (!_hints.TryGetValue(lam.Pos, out types!) || types.Length != n)
                throw new SlimCsException("ラムダの型が決まりません (デリゲート型の引数か変数に渡します)", lam.Pos);
            foreach (var t in types) if (!IsSupported(t)) throw new SlimCsException($"型 '{t}' は使えません", lam.Pos);
            var ret = InferLambdaReturn(lam, types);
            if (ret == TVoid) return n == 0 ? ActionTypes[0] : Generic(ActionTypes[n], types);
            var args = new Type[n + 1];
            types.CopyTo(args, 0);
            args[n] = ret;
            return Generic(FuncTypes[n], args);
        }

        /// <summary>The type a lambda's body returns (void: none), from compiling a copy of it and throwing the code away.</summary>
        Type InferLambdaReturn(LambdaExpr lam, Type[] types)
        {
            var copy = Parser.Reparse(lam);
            int code = _code.Count, pool = _pool.Count, lams = _lamSizes.Count, tagInfos = _tagInfos.Count, eh = _eh.Count, busy = _busyJumps.Count, fixes = _fixInfos.Count, hidden = _hidden;
            var saved = (_barrier, _lastInc, _lastMov, _lastAdd, _maxVal, _maxRef, _lamVal, _lamRef, _ehOps);
            var savedEnv = (_pinVal, _pinRef, _envs.Count);
            var savedCapState = (_capIdx, _capVal, _capValEnd, _capRef, _capRefEnd);
            _inferred = null;
            try
            {
                CompileLambda(copy, new LambdaInfo { DelegateType = typeof(Action) }, types);
                return _inferred!;
            }
            finally
            {
                _code.RemoveRange(code, _code.Count - code);
                while (_posMap.Count > 0 && _posMap[_posMap.Count - 2] > code) _posMap.RemoveRange(_posMap.Count - 2, 2);
                TruncatePool(pool);
                _lamSizes.RemoveRange(lams, _lamSizes.Count - lams);
                _capSizes.RemoveRange(lams, _capSizes.Count - lams);
                _tagInfos.RemoveRange(tagInfos, _tagInfos.Count - tagInfos);
                _eh.RemoveRange(eh, _eh.Count - eh);
                _busyJumps.RemoveRange(busy, _busyJumps.Count - busy);
                for (int i = fixes; i < _fixInfos.Count; i++) _fixInfos[i].Fixups = null;
                _fixInfos.RemoveRange(fixes, _fixInfos.Count - fixes);
                foreach (var info in _fixInfos) info.Fixups!.RemoveAll(f => f.Pos >= code);
                _sitePatches.RemoveAll(f => f.Pos >= code);
                _enumLoops.RemoveAll(l => l.Start >= code);
                _lamRanges.RemoveAll(r => r.Start >= code);
                _hidden = hidden;
                (_barrier, _lastInc, _lastMov, _lastAdd, _maxVal, _maxRef, _lamVal, _lamRef, _ehOps) = saved;
                (_capIdx, _capVal, _capValEnd, _capRef, _capRefEnd) = savedCapState;
                (_pinVal, _pinRef) = (savedEnv._pinVal, savedEnv._pinRef);
                _envs.RemoveRange(savedEnv.Count, _envs.Count - savedEnv.Count);
            }
        }

        Type? _inferred; // set by CompileLambda when it only infers the return type

        void IntoLambda(LambdaExpr lam, int dst)
        {
            var dt = lam.DelegateType!;
            var inv = InvokeOf(dt)!;
            var ps = Params(inv);
            var ret = inv.ReturnType;
            // Func<ScriptObject, bool> standing for Func<Enemy, bool>: the parameters / result as the script's types
            Type[]? sig = null; Type? sigRet = null;
            if (dt is ScriptGenericType)
            {
                sig = new Type[ps.Length];
                for (int i = 0; i < ps.Length; i++) sig[i] = Unerase(ps[i].ParameterType, dt, inv, i);
                sigRet = Unerase(ret, dt, inv);
                dt = ScriptTypes.Erase(dt);
            }
            for (int i = 0; i < ps.Length; i++)
                if (lam.Params[i].TypeName != null && ResolveTypeOrThrow(lam.Params[i].TypeName!, lam.Params[i].Pos) is var wt && wt != ps[i].ParameterType && !(sig != null && ReferenceEquals(wt, sig[i])))
                    throw new SlimCsException($"ラムダの引数 '{lam.Params[i].Name}' は {Name(ps[i].ParameterType)} でなければなりません", lam.Params[i].Pos);
            if (dst < 0) dst = Temp(dt);
            var info = new LambdaInfo { DelegateType = dt, MaxDepth = _engine?.MaxDepth ?? 100000, MaxSteps = _engine?.MaxSteps ?? 0, SigParams = sig, SigRet = sigRet };
            bool intoLocal = _lamIntoLocal;
            if (!intoLocal) _anonLambda = true;
            _lamIntoLocal = false; // a lambda inside this one is not the variable's
            info.Envs = _lamNoEscape && !lam.IsAsync ? null : ClosureEnvs(lam, true, intoLocal && !lam.IsAsync ? _lamLocalName : null); // (an async lambda outlives the call: a closure)
            _lamNoEscape = false; // (not the lambdas inside it)
            int cacheSlot = CompileLambda(lam, info);
            Emit(info.Envs != null ? Op.MkClosure : Op.MkLambda, dst, PoolIndex(info), cacheSlot);
        }

        /// <summary>
        /// Compiles the lambda's code in place (jumped over) and fills info. Returns the reference slot that caches its delegate
        /// (the third operand of MkLambda).
        /// </summary>
        /// <summary>A lambda's parameters as locals (captured ones copied into their scope instance's slots), their slots.</summary>
        int[] DeclareLambdaParams(LambdaExpr lam, Type[] pts, Dictionary<string, (int X, int Sr)> recycleSlots, bool infer)
        {
            var slots = new int[pts.Length];
            for (int i = 0; i < pts.Length; i++)
            {
                var pl = Declare(lam.Params[i].Name, pts[i], lam.Params[i].Pos);
                pl.Enum ??= EnumTag(lam.Params[i].TypeName);
                slots[i] = pl.Slot;
                if (recycleSlots.ContainsKey(pl.Name)) _recycleParams.Add(pl);
            }
            _recycleSlots = recycleSlots;
            if (!infer)
            {
                // one instance per call: captured parameters are copied into fixed slots (the caller writes the parameter
                // slots before EnvClose could save the last call's values)
                EndInstance();
                var env = BeginInstance((object?)lam.Block ?? lam.Body, fnBody: true);
                if (env != null)
                    for (int i = 0; i < pts.Length; i++)
                        if (env.Names.Contains(lam.Params[i].Name))
                        {
                            var copy = Declare(lam.Params[i].Name, pts[i], lam.Params[i].Pos);
                            copy.Enum ??= EnumTag(lam.Params[i].TypeName);
                            EmitMove(copy.Slot, slots[i], pts[i]);
                        }
                EndStatement();
            }
            return slots;
        }

        /// <summary>A lambda's body: inferring its return type, an async / iterator body, an expression or a block.</summary>
        void LambdaBody(LambdaExpr lam, LambdaInfo info, Type ret, bool infer, bool iter, bool asy)
        {
            if (infer && lam.IsAsync) InferAsync(lam);
            else if (infer)
            {
                if (lam.Body != null)
                {
                    var bt = Bind(lam.Body);
                    if (IsMarker(bt)) throw new SlimCsException("値のない式です", lam.Body.Pos);
                    _result = bt == TVoid ? null : bt;
                }
                else Statement(lam.Block!);
                _inferred = _result == null ? TVoid : _result == TNull ? typeof(object) : _result;
            }
            else if (asy) AsyncBody(lam, info, ret);
            else if (lam.Body != null)
            {
                if (ret == TVoid)
                {
                    var bt = Bind(lam.Body);
                    if (bt == TVoid || lam.Body is AssignExpr || lam.Body is CallExpr || lam.Body is UnaryExpr { Op: "++" } || lam.Body is UnaryExpr { Op: "--" }) Into(lam.Body, -1);
                    else Any(lam.Body);
                }
                else ReturnValue(lam.Body);
                EndStatement();
            }
            else if (iter) IteratorBody(lam, info, ret);
            else Statement(lam.Block!);
        }

        int CompileLambda(LambdaExpr lam, LambdaInfo info, Type[]? inferFor = null)
        {
            var dt = info.DelegateType;
            var inv = InvokeOf(dt)!;
            bool infer = inferFor != null; // the return type is not known: find it (the code is thrown away)
            var pts = inferFor ?? info.SigParams ?? Array.ConvertAll(Params(inv), p => p.ParameterType);
            var ret = info.SigRet ?? inv.ReturnType;

            var over = new Label();
            EmitJump(Op.Jmp, over);
            int entry = _code.Count;
            _barrier = entry; _lastInc = _lastMov = -1;

            // ---- enter: own frame region, own return target ----
            var saved = (_result, _void, _sawVoidReturn, _end, _loops, _resVal, _resRef, _localVal, _val, _localRef, _ref, _outerMaxVal, _outerMaxRef, _lamVal, _lamRef);
            var savedEh = (_fins, _catchEx, _owner);
            var savedFn = (_curFn, _curBaseVal, _curBaseRef);
            var savedIter = (_itSlot, _iterElem, _asyncIt, _asyncCont, _asyncRet, _asyncInferring);
            _asyncInferring = false;
            _itSlot = -1; _asyncIt = -1; // (a lambda inside an iterator / async body is not the iterator / async function)
            if (!infer && Predicted != null && Predicted.Contains(lam.Pos)) _mispredicted = true;
            bool iter = !infer && IsIterator(lam);
            bool asy = !infer && lam.IsAsync;
            var savedInPlace = _inPlace;
            _inPlace = InPlaceNames((object?)lam.Block ?? lam.Body, _mutating);
            var savedNoRecycle = _noRecycle;
            _noRecycle = false;
            _fins = new List<(Label, int)>(); _catchEx = new List<int>(); _owner = entry;
            int index = _lamSizes.Count;
            _lamSizes.Add((0, 0));
            _capSizes.Add((0, 0)); // (same index: CompilerClosures)
            var savedCap = (_capIdx, _capVal, _capValEnd, _capRef, _capRefEnd);
            _capIdx = index; _capVal = _capRef = -1;
            var capNeed = PassCap(index);
            bool pass2 = _lamVal >= 0;
            if (_tags && ROwn(index) >= MaxRegions) throw new TagOverflow();
            // (one pass: a numbering of its own, laid out at the end: CompilerRelocate)
            int baseVal = pass2 ? _lamVal : _tags ? TagV(ROwn(index)) : _maxVal, baseRef = pass2 ? _lamRef : _tags ? TagR(ROwn(index)) : _maxRef;
            if (pass2)
            {
                var own = index < _lamSizesIn!.Count ? _lamSizesIn[index] : default; // (none: a lambda only inferred, never compiled in pass 1: LINQ written as a loop, CompilerLinq)
                _lamVal = baseVal + own.Val + capNeed.Val; _lamRef = baseRef + own.Ref + capNeed.Ref; // nested lambdas go after this one's own slots (and its captured region)
            }
            _lamDepth++;
            var savedPins = (_pinVal, _pinRef);
            _pinVal = baseVal; _pinRef = baseRef;
            _envs.Add(null); // the parameters: not the outer scope's captured variables (BeginInstance below)
            _curFn = info; _curBaseVal = baseVal; _curBaseRef = baseRef;
            _localVal = _val = _outerMaxVal = baseVal;
            _localRef = _ref = _outerMaxRef = baseRef;

            int cache = _localRef++;
            var savedRecycleSlots = (_recycleSlots, _recycleParams);
            _recycleSlots = null; _recycleParams = new HashSet<Local>();
            var ri0 = Info(((object?)lam.Block ?? lam.Body)!);
            var pnames = new List<string>(); foreach (var p in lam.Params) pnames.Add(p.Name);
            var recycleSlots = RecycleSlots(ri0, ri0.Captured, pnames);
            var savedCaptured = (_capturedNames, _tryDepth);
            _capturedNames = ri0.Captured; _tryDepth = 0;
            if (infer) { _resRef = _localRef++; _resVal = _localVal; _localVal += 64; }
            else if (ret != TVoid)
            {
                if (IsRef(ret)) _resRef = _localRef++;
                else { _resVal = _localVal; _localVal += SlotBytes(ret); }
            }
            int resSlot = ret == TVoid ? 0 : IsRef(ret) ? _resRef : _resVal;
            info.BusySlot = _localVal; // 1 while the lambda runs (see LambdaInfo.BusySlot)
            _localVal += 8;
            if (pass2) ReserveCap(capNeed);
            else if (_tags) TagCap(RCap(index));
            _val = _localVal; _ref = _localRef;
            _maxVal = Math.Max(_maxVal, _localVal); _maxRef = Math.Max(_maxRef, _localRef);
            _outerMaxVal = _localVal; _outerMaxRef = _localRef;

            _result = ret == TVoid ? null : ret;
            _void = ret == TVoid && !infer;
            _sawVoidReturn = false;
            _end = new Label();
            _loops = new List<(Label, Label, int)>();

            int mark = PushScope();
            var slots = DeclareLambdaParams(lam, pts, recycleSlots, infer);
            LambdaBody(lam, info, ret, infer, iter, asy);
            EndInstance();
            PopScope(mark);
            (_pinVal, _pinRef) = savedPins;
            Mark(_end);
            int retAt = _code.Count;
            Emit(Op.RetF);
            if (!infer && !iter && !asy) HostCopy(entry, info); // (an iterator's call only makes it: the general path)
            // Jmp to the RetF => RetJ (after HostCopy: the copy keeps its Jmp to its own Ret)
            foreach (int p in _jmps)
                if (p >= entry && p < retAt && _code[p] == Op.Jmp && _code[p + 1] == retAt) _code[p] = Op.RetJ;

            // ---- leave ----
            _lamSizes[index] = (_outerMaxVal - baseVal, _outerMaxRef - baseRef);
            int nextVal = _lamVal, nextRef = _lamRef;
            (_result, _void, _sawVoidReturn, _end, _loops, _resVal, _resRef, _localVal, _val, _localRef, _ref, _outerMaxVal, _outerMaxRef, _lamVal, _lamRef) = saved;
            (_fins, _catchEx, _owner) = savedEh;
            (_curFn, _curBaseVal, _curBaseRef) = savedFn;
            (_itSlot, _iterElem, _asyncIt, _asyncCont, _asyncRet, _asyncInferring) = savedIter;
            _inPlace = savedInPlace;
            _noRecycle = savedNoRecycle;
            (_recycleSlots, _recycleParams) = savedRecycleSlots;
            _lamDepth--;
            (_capturedNames, _tryDepth) = savedCaptured;
            (_capIdx, _capVal, _capValEnd, _capRef, _capRefEnd) = savedCap;
            if (pass2) { _lamVal = nextVal; _lamRef = nextRef; } // siblings after this lambda and its children

            Mark(over);
            if (!infer) _lamRanges.Add(new LamRange { Entry = entry, Start = entry, End = _code.Count });
            info.Entry = entry;
            info.ParamSlots = slots;
            info.ResultSlot = resSlot;
            info.ParamTypes = Array.ConvertAll(pts, ScriptTypes.Erase); // the runtime types (Lam shapes)
            info.ReturnType = ScriptTypes.Erase(ret);
            info.ValBase = baseVal; info.ValSize = _lamSizes[index].Val; info.RefBase = baseRef; info.RefSize = _lamSizes[index].Ref;
            if (_tags) _tagInfos.Add((info, index));
            return cache;
        }

        /// <summary>
        /// Light path for calls from C# (Lam.Invoke). The body [entry, RetF] was just emitted. When every instruction in it is on
        /// the allow-list of tools/gen_vm.py (Op.Tier) and every jump stays inside it, emit a second copy that ends with Ret:
        /// the host runs it with a plain Vm.Exec, with no call-stack push, no try, no frame-region save.
        ///   tier 1 (pure): nothing in the body can run user code, so the lambda cannot be entered again while it runs.
        ///   tier 2: it calls host code (properties, indexers, operators, ToString, ...), which may call the lambda again:
        ///           Invoke still checks and sets Busy, and takes the general path when the lambda is already running.
        /// Lambdas with script-level calls, try, loop step limits or nested lambdas keep the general path only.
        /// </summary>
        void HostCopy(int entry, LambdaInfo info)
        {
            int end = _code.Count - 1; // the RetF
            foreach (var e in _eh) if (e.Owner == entry) return; // a try in the body: its handlers need ExecEh (no instruction shows it)
            byte tier = 1;
            for (int ip = entry; ip < end;)
            {
                int op = _code[ip], len, t;
                if (op == Op.Ext) { int sub = _code[ip + 1]; t = Op.ExtTier[sub]; len = 2 + Op.ExtArity[sub]; }
                else
                {
                    t = Op.Tier[op];
                    len = op == Op.CallW ? 4 + _code[ip + 3] : op == Op.CallD || op == Op.CallR ? 3 + _code[ip + 2] : 1 + Op.Arity[op];
                    int j = Op.JumpAt[op];
                    if (j != 0 && (_code[ip + j] < entry || _code[ip + j] > end)) return;
                }
                if (t == 0) return;
                if (t == 2) tier = 2;
                ip += len;
            }

            int start = _code.Count, delta = start - entry;
            for (int ip = entry; ip < end;)
            {
                int op = _code[ip];
                int len = op == Op.Ext ? 2 + Op.ExtArity[_code[ip + 1]]
                    : op == Op.CallW ? 4 + _code[ip + 3] : op == Op.CallD || op == Op.CallR ? 3 + _code[ip + 2] : 1 + Op.Arity[op];
                int at = _code.Count;
                for (int k = 0; k < len; k++) _code.Add(_code[ip + k]);
                if (op != Op.Ext && Op.JumpAt[op] != 0) _code[at + Op.JumpAt[op]] += delta;
                ip += len;
            }
            _code.Add(Op.Ret); // in place of RetF: leaves the VM loop the host started
            // code words filled in later (Fix, call sites' spare boxes) inside the body: the copy's too
            for (int i = 0, cnt = _sitePatches.Count; i < cnt; i++)
                if (_sitePatches[i].Pos >= entry && _sitePatches[i].Pos < end) _sitePatches.Add((_sitePatches[i].Pos + delta, _sitePatches[i].Site));
            foreach (var fi in _fixInfos)
            {
                var fl = fi.Fixups!;
                for (int i = 0, cnt = fl.Count; i < cnt; i++)
                    if (fl[i].Pos >= entry && fl[i].Pos < end) fl.Add((fl[i].Pos + delta, fl[i].What, fl[i].Index));
            }
            // foreach loops in the body: the copy's too (LoopCleanup)
            for (int i = 0, cnt = _enumLoops.Count; i < cnt; i++)
                if (_enumLoops[i].Start >= entry && _enumLoops[i].End <= end) { var l = _enumLoops[i]; l.Start += delta; l.End += delta; _enumLoops.Add(l); }
            // error positions: the copy reports where the original does (pairs (end offset, position), in code order)
            int n = _posMap.Count;
            for (int i = 0; i < n; i += 2)
                if (_posMap[i] > entry && _posMap[i] <= end + 1) { _posMap.Add(_posMap[i] + delta); _posMap.Add(_posMap[i + 1]); }
            _barrier = _code.Count; _lastInc = _lastMov = -1;
            info.HostEntry = start;
            info.HostTier = tier;
        }

        static readonly Type[] FuncTypes = { typeof(Func<>), typeof(Func<,>), typeof(Func<,,>), typeof(Func<,,,>), typeof(Func<,,,,>), typeof(Func<,,,,,>), typeof(Func<,,,,,,>), typeof(Func<,,,,,,,>), typeof(Func<,,,,,,,,>), typeof(Func<,,,,,,,,,>), typeof(Func<,,,,,,,,,,>), typeof(Func<,,,,,,,,,,,>), typeof(Func<,,,,,,,,,,,,>) };
        static readonly Type[] ActionTypes = { typeof(Action), typeof(Action<>), typeof(Action<,>), typeof(Action<,,>), typeof(Action<,,,>), typeof(Action<,,,,>), typeof(Action<,,,,,>), typeof(Action<,,,,,,>), typeof(Action<,,,,,,,>), typeof(Action<,,,,,,,,>), typeof(Action<,,,,,,,,,>), typeof(Action<,,,,,,,,,,>), typeof(Action<,,,,,,,,,,,>) };

        /// <summary>
        /// Local functions of a statement list: declares a delegate-typed local for each and creates its delegate now, so the
        /// functions can be called before their declarations (and call each other). The bodies are compiled where they are written
        /// (they see the variables declared above them); the delegate reads the code address when it is invoked.
        /// </summary>
        void HoistFunctions(List<Stmt> stmts)
        {
            bool any = false;
            foreach (var s in stmts) if (s is FuncDeclStmt || s is ClassDeclStmt || s is EnumDeclStmt || s is TypeAliasStmt) { any = true; break; }
            if (!any) return;
            // the types in the signatures may need the usings written above the functions
            foreach (var s in stmts) if (s is UsingStmt us && !_usings.Contains(us.Namespace)) { _usings.Add(us.Namespace); TypeNamesChanged(); }
            _mutating.UnionWith(MutatingMethods(stmts));
            DeclareClasses(stmts);
            _valueFuncs = _envs.Count > 0 ? ValueFuncs(stmts) : null;
            foreach (var s in stmts) if (s is FuncDeclStmt fd) Hoist(fd);
            _valueFuncs = null;
            foreach (var s in stmts)
                if (s is ClassDeclStmt cd)
                    for (int i = 0; i < cd.Methods.Count; i++)
                    {
                        var f = cd.Methods[i].Func;
                        Hoist(f);
                        // the method's delegate goes into its ScriptType (host calls: ScriptObject.Invoke)
                        Emit(Op.ClsMethod, PoolIndex(cd.Type!.Class), i, _locals[f.Name].Slot);
                    }
        }

        readonly Dictionary<string, List<string>> _overloads = new Dictionary<string, List<string>>();
        readonly Dictionary<string, string> _scriptExt = new Dictionary<string, string>(); // extension method name -> its function ("Class.M")

        /// <summary>A span argument passes its array, start and length (-1: to the end) to the parameters x`a, x`o, x`n.</summary>
        static void ExpandSpanArgs(CallExpr c, bool[] spanAt)
        {
            Snap(c);
            var args = new List<Expr>();
            int k = 0;
            for (int j = 0; j < spanAt.Length && k < c.Args.Count; k++)
            {
                var a = c.Args[k];
                if (!spanAt[j]) { args.Add(a); j++; continue; }
                var se = a as SpanExpr;
                args.Add(se != null ? se.Arr : a);
                args.Add(se != null ? se.Off : new LitExpr { Pos = a.Pos, Value = 0, Type = typeof(int) });
                args.Add(se?.Len ?? new LitExpr { Pos = a.Pos, Value = -1, Type = typeof(int) });
                j += 3;
            }
            for (; k < c.Args.Count; k++) args.Add(c.Args[k]);
            c.Args.Clear(); c.Args.AddRange(args);
        }

        /// <summary>`ref a[i]` to a `ref T x` parameter that moves along its array (Parser.CellParam): the arguments a, i.</summary>
        static void ExpandElemArgs(CallExpr c, bool[] elemAt)
        {
            Snap(c);
            var args = new List<Expr>();
            int k = 0;
            for (int j = 0; j < elemAt.Length && k < c.Args.Count; k++)
            {
                var a = c.Args[k];
                if (!elemAt[j]) { args.Add(a); j++; continue; }
                if (!(a is RefArgExpr { Mod: "ref", Operand: IndexExpr { Elem: null, Args: { Count: 1 } } ix })) throw new SlimCsException($"引数 {k + 1} には ref 配列[添字] が必要です", a.Pos);
                args.Add(ix.Target); args.Add(ix.Args[0]);
                j += 2;
            }
            for (; k < c.Args.Count; k++) args.Add(c.Args[k]);
            c.Args.Clear(); c.Args.AddRange(args);
        }

        /// <summary>t as the compiler reads type names back (long?, List&lt;int&gt;, int[]).</summary>
        static string SourceName(Type t)
        {
            if (t.IsArray) return SourceName(t.GetElementType()!) + "[]";
            if (Nullable.GetUnderlyingType(t) is Type u) return SourceName(u) + "?";
            if (t.IsConstructedGenericType)
            {
                var n = t.GetGenericTypeDefinition().FullName!;
                return n.Substring(0, n.IndexOf('`')) + "<" + string.Join(",", Array.ConvertAll(t.GetGenericArguments(), SourceName)) + ">";
            }
            return t.FullName!;
        }

        int _cellCount;

        /// <summary>out / ref arguments of a script function: a new cell per call (Before), then the value copied back (After).</summary>
        void ExpandRefArgs(CallExpr c, Type?[] refAt)
        {
            Snap(c);
            for (int k = 0; k < c.Args.Count && k < refAt.Length; k++)
            {
                var et = refAt[k];
                if (et == null) continue;
                if (!(c.Args[k] is RefArgExpr ra) || ra.Mod == "in") throw new SlimCsException($"引数 {k + 1} には out / ref が必要です", c.Args[k].Pos);
                if (_val != _localVal || _ref != _localRef) throw new SlimCsException("ここでは out / ref の引数は使えません (呼び出しを文にします)", ra.Pos);
                if (ra.Operand == null)
                {
                    var dt = ra.DeclVar ? et : ra.DeclType ?? ResolveTypeOrThrow(ra.DeclTypeName!, ra.Pos);
                    Declare(ra.DeclName!, dt, ra.Pos);
                    ra.Operand = new NameExpr { Pos = ra.Pos, Name = ra.DeclName! };
                }
                string cell = "`c" + _cellCount++;
                var cellType = typeof(Ref<>).MakeGenericType(ScriptTypes.Erase(et));
                Declare(cell, cellType, ra.Pos);
                var mk = new NewExpr { Pos = ra.Pos, TypeName = "SlimCs.Ref<" + SourceName(ScriptTypes.Erase(et)) + ">" };
                (c.Before ??= new List<Expr>()).Add(new AssignExpr { Pos = ra.Pos, Op = "=", Target = new NameExpr { Pos = ra.Pos, Name = cell }, Value = mk });
                var val = new MemberExpr { Pos = ra.Pos, Target = new NameExpr { Pos = ra.Pos, Name = cell }, Name = "Value" };
                if (ra.Mod == "ref") c.Before.Add(new AssignExpr { Pos = ra.Pos, Op = "=", Target = val, Value = ra.Operand });
                Expr back = new MemberExpr { Pos = ra.Pos, Target = new NameExpr { Pos = ra.Pos, Name = cell }, Name = "Value" };
                if (et is ScriptClassType) back = new CastExpr { Pos = ra.Pos, To = et, Operand = back };
                (c.After ??= new List<Expr>()).Add(new AssignExpr { Pos = ra.Pos, Op = "=", Target = ra.Operand, Value = back });
                c.Args[k] = new NameExpr { Pos = ra.Pos, Name = cell };
            }
            if (c.Before != null) foreach (var b in c.Before) Bind(b);
            if (c.After != null) foreach (var a in c.After) Bind(a);
        }

        /// <summary>Per parameter: is it the x`a of a span parameter (x`a, x`o, x`n)?</summary>
        static bool[]? SpanParams(LambdaExpr lam)
        {
            bool[]? r = null;
            for (int i = 0; i + 2 < lam.Params.Count; i++)
                if (lam.Params[i].Name.EndsWith("`a", System.StringComparison.Ordinal) && lam.Params[i + 1].Name.EndsWith("`o", System.StringComparison.Ordinal)) (r ??= new bool[lam.Params.Count])[i] = true;
            return r;
        }

        /// <summary>The overload of a script function whose parameters take the arguments (exact types first).</summary>
        string PickScriptOverload(List<string> names, List<Expr> args, int pos)
        {
            var ats = new Type[args.Count];
            for (int i = 0; i < ats.Length; i++)
                ats[i] = args[i] is SpanExpr || args[i] is LambdaExpr { DelegateType: null } ? TVoid
                    : args[i] is RefArgExpr ra ? (ra.Operand != null ? typeof(Ref<>).MakeGenericType(ScriptTypes.Erase(Bind(ra.Operand))) : TVoid) // a cell parameter: Ref<T>
                    : Bind(args[i]);
            string? best = null; int bestScore = -1;
            foreach (var n in names)
            {
                var f = _locals[n].Func!;
                var ps = f.SigParams ?? (Params(InvokeOf(f.DelegateType)!) is var pi ? Array.ConvertAll(pi, p => p.ParameterType) : null)!;
                if (f.SpanAt != null)
                {
                    // a span parameter takes one argument: compare with its array type
                    var vis = new List<Type>();
                    for (int j = 0; j < ps.Length; j++) { vis.Add(ps[j]); if (f.SpanAt[j]) j += 2; }
                    ps = vis.ToArray();
                }
                if (f.ParamsLast && ParamsExpanded(ps, args, ats))
                {
                    // the elements of a `params T[]`: compared with T
                    var el = ps[ps.Length - 1].GetElementType()!;
                    var exp = new Type[ats.Length];
                    for (int j = 0; j < exp.Length; j++) exp[j] = j < ps.Length - 1 ? ps[j] : el;
                    ps = exp;
                }
                int req = ps.Length;
                if (f.Defaults != null && f.SpanAt == null) while (req > 0 && f.Defaults[req - 1] != null) req--;
                if (ats.Length < req || ats.Length > ps.Length) continue;
                int score = 0; bool ok = true;
                for (int i = 0; i < ats.Length && ok; i++)
                {
                    var at = args[i] is SpanExpr sa ? Bind(sa.Arr) : ats[i];
                    if (args[i] is RefArgExpr { Operand: null } && ps[i].IsGenericType && ps[i].GetGenericTypeDefinition() == typeof(Ref<>)) { score++; continue; } // out var x
                    if (args[i] is LambdaExpr { DelegateType: null } la)
                    {
                        // a lambda: a delegate parameter taking as many arguments (its types come from the one picked)
                        if (!(typeof(Delegate).IsAssignableFrom(ps[i]) && InvokeOf(ps[i]) is System.Reflection.MethodInfo li && Params(li).Length == la.Params.Count)) ok = false;
                        continue;
                    }
                    if (at == ps[i]) score++;
                    else if (!ImplicitlyConvertible(at, ps[i]) && !ConstFits(args[i], ps[i])) ok = false;
                }
                if (ok && score > bestScore) { best = n; bestScore = score; }
            }
            return best ?? throw new SlimCsException($"関数 '{names[0]}' に合うオーバーロードがありません", pos);
        }

        /// <summary>A call of a function whose last parameter is `params T[]` passes the elements (not one T[] / null in its place).</summary>
        bool ParamsExpanded(Type[] ps, List<Expr> args, Type[] ats)
        {
            int last = ps.Length - 1;
            if (args.Count != ps.Length) return args.Count >= last;
            return !(ats[last] == TNull || ImplicitlyConvertible(ats[last], ps[last]));
        }

        /// <summary>f(a, b, c) of `f(params int[] xs)`: the trailing arguments as one new array.</summary>
        void ExpandParams(CallExpr c, LambdaInfo f)
        {
            var ps = f.SigParams ?? Array.ConvertAll(Params(InvokeOf(f.DelegateType)!), p => p.ParameterType);
            var ats = new Type[c.Args.Count];
            for (int i = 0; i < ats.Length; i++) ats[i] = c.Args[i] is LambdaExpr || c.Args[i] is RefArgExpr ? TVoid : Bind(c.Args[i]);
            if (!ParamsExpanded(ps, c.Args, ats)) return;
            int last = ps.Length - 1;
            var na = new NewArrayExpr { Pos = c.Pos, Elem = ps[last].GetElementType()!, Init = new List<Expr>() };
            for (int i = last; i < c.Args.Count; i++) na.Init.Add(c.Args[i]);
            Snap(c);
            c.Args.RemoveRange(last, c.Args.Count - last);
            c.Args.Add(na);
        }

        void Hoist(FuncDeclStmt fd)
        {
            var lam = fd.Lambda;
            int n = lam.Params.Count;
            if (n >= FuncTypes.Length) throw new SlimCsException($"関数の引数は {FuncTypes.Length - 1} 個までです", fd.Pos);
            var args = new List<Type>();
            foreach (var p in lam.Params) args.Add(p.Type ?? ResolveTypeOrThrow(p.TypeName!, p.Pos));
            if (!fd.IsVoid) args.Add(fd.ReturnType ??= ResolveTypeOrThrow(fd.ReturnTypeName!, fd.Pos));
            var erased = args.ConvertAll(ScriptTypes.Erase);
            foreach (var t in erased) if (!IsSupported(t)) throw new SlimCsException($"型 '{t}' は使えません", fd.Pos);
            var open = fd.IsVoid ? ActionTypes[n] : FuncTypes[n];
            var dt = args.Count == 0 ? open : Generic(open, erased.ToArray());
            lam.DelegateType = dt;
            lam.Type = dt;
            if (_locals.TryGetValue(fd.Name, out var same) && same.Func != null)
            {
                // an overload: declared as Name`k, calls pick one by their argument types (Compiler.PickScriptOverload)
                if (!_overloads.TryGetValue(fd.Name, out var ovs)) _overloads[fd.Name] = ovs = new List<string> { fd.Name };
                var spanAt = SpanParams(lam);
                foreach (var o in ovs)
                    if (System.Linq.Enumerable.SequenceEqual(_locals[o].Func!.SigParams ?? Array.ConvertAll(Params(InvokeOf(_locals[o].Func!.DelegateType)!), q => q.ParameterType), args.GetRange(0, n))
                        && System.Linq.Enumerable.SequenceEqual(_locals[o].Func!.SpanAt ?? new bool[n], spanAt ?? new bool[n])) // (M(Span<T>) beside M(T[], int, int))
                        throw new SlimCsException($"関数 '{fd.Name}' は既に宣言されています", fd.Pos);
                Undo(UndoKind.FuncName, fd, fd.Name);
                ovs.Add(fd.Name += "`" + ovs.Count);
            }
            var local = Declare(fd.Name, dt, fd.Pos);
            local.Enum ??= EnumTag(fd.ReturnTypeName); // (a function: the enum it returns)
            fd.Info = local.Func = new LambdaInfo { DelegateType = dt, MaxDepth = _engine?.MaxDepth ?? 100000, MaxSteps = _engine?.MaxSteps ?? 0, InlineCtor = fd.InlineCtor, DeclIn = _curFn };
            fd.Info.SpanAt = SpanParams(lam);
            for (int i = 0; i + 1 < lam.Params.Count; i++)
                if (lam.Params[i].Name.EndsWith("`ra", System.StringComparison.Ordinal) && lam.Params[i + 1].Name.EndsWith("`ro", System.StringComparison.Ordinal)) (fd.Info.ElemAt ??= new bool[lam.Params.Count])[i] = true;
            fd.Info.HasLambdas = Info(((object?)lam.Block ?? lam.Body)!).Captured.Count > 0;
            if (fd.Name.EndsWith("..ctor", System.StringComparison.Ordinal) || fd.Name.Contains("..ctor`"))
                if (lam.Block is BlockStmt { Body: { Count: 1 } cb } && cb[0] is ExprStmt { E: CallExpr { HasThis: true, Callee: NameExpr ccn } chainCall } && ccn.Name.EndsWith("..ctor", System.StringComparison.Ordinal)
                    && chainCall.Args.TrueForAll(a => a is LitExpr || a is NameExpr na && lam.Params.Exists(p => p.Name == na.Name)))
                { fd.Info.ChainOnly = chainCall; fd.Info.ChainParams = lam.Params.ConvertAll(p => p.Name).ToArray(); }
            {
                // struct parameters the function never changes in place: callers pass their box (no copy)
                var inPlace = InPlaceNames((object?)lam.Block ?? lam.Body, _mutating);
                fd.Info.CopyParam = new bool[n];
                for (int i = 0; i < n; i++) fd.Info.CopyParam[i] = inPlace.Contains(lam.Params[i].Name);
            }
            if (fd.IsExtension)
            {
                string bare = fd.Name.Contains("`") ? fd.Name.Substring(0, fd.Name.IndexOf('`')) : fd.Name;
                _scriptExt[bare.Substring(bare.LastIndexOf('.') + 1)] = bare;
            }
            for (int i = 0; i < n; i++)
                if (lam.Params[i].Name.EndsWith("`r", System.StringComparison.Ordinal) && lam.Params[i].TypeName is string rtn && rtn.StartsWith("SlimCs.Ref<", System.StringComparison.Ordinal))
                    (fd.Info.RefAt ??= new Type?[n])[i] = ResolveTypeOrThrow(rtn.Substring(11, rtn.Length - 12), lam.Params[i].Pos);
            fd.Info.ParamsLast = lam.ParamsLast;
            fd.Info.ParamNames = new string[n];
            for (int i = 0; i < n; i++) { var pn = lam.Params[i].Name; int q = pn.IndexOf('`'); fd.Info.ParamNames[i] = q < 0 ? pn : pn.Substring(0, q); }
            if (lam.Defaults != null)
            {
                fd.Info.Defaults = new Expr?[n];
                for (int i = 0; i < n; i++) fd.Info.Defaults[i] = lam.Defaults.TryGetValue(lam.Params[i].Name, out var dv) ? dv : null;
            }
            for (int i = 0; i < args.Count; i++)
                if (!ReferenceEquals(args[i], erased[i]))
                {
                    fd.Info.SigParams = args.GetRange(0, n).ToArray();
                    fd.Info.SigRet = fd.IsVoid ? TVoid : args[n];
                    break;
                }
            // `=> expr` without calls, assignments or outside names: calls compile the expression in place
            if (lam.BodyStart >= 0 && lam.Body != null && !fd.IsVoid && !lam.IsAsync && !(Environment.GetEnvironmentVariable("SLIMCS_NOINLINE") is string ni && (ni == "1" || Array.IndexOf(ni.Split(','), fd.Name) >= 0)))
            {
                var names = new HashSet<string>();
                foreach (var p in lam.Params) names.Add(p.Name);
                if (Inlinable(lam.Body, names)) fd.Info.InlineLam = lam;
            }
            fd.Info.Name = fd.Name;
            if (fd.Info.InlineLam == null)
            {
                // (the tree decides it: walked once, not in each pass)
                if (fd.Inlinable == null) { fd.Inlinable = BlockInlinable(fd, out var why); fd.NotInlinableWhy = why; }
                fd.Info.NoInline = fd.NotInlinableWhy;
                if (fd.Inlinable == true) fd.Info.InlineBlock = lam;
            }

            _localFuncs[Bare(fd.Name)] = fd.Lambda;
            // used as a value inside a scope that runs more than once: a closure of the running instance (CompilerClosures)
            if (_valueFuncs != null && _valueFuncs.Contains(Bare(fd.Name))) fd.Info.Envs = ClosureEnvs(lam, false);
            Emit(fd.Info.Envs != null ? Op.MkClosure : Op.MkLambda, local.Slot, PoolIndex(fd.Info), 0); // the cache slot is known once the body is compiled
            fd.Patch = _code.Count - 1;
            _lastInc = _lastMov = -1;
        }

        readonly List<LambdaInfo> _fixInfos = new List<LambdaInfo>();
        readonly List<int> _busyJumps = new List<int>(); // positions of the `JmpIf busy` of fast calls

        /// <summary>Reserves a code word that gets info's entry / busy slot / parameter slot / result slot (see LambdaInfo.Fixups).</summary>
        void Fix(LambdaInfo info, int what, int index = 0)
        {
            if (info.Fixups == null) { info.Fixups = new List<(int, int, int)>(); _fixInfos.Add(info); }
            info.Fixups.Add((_code.Count, what, index));
            _code.Add(0);
        }

        void ApplyFixups()
        {
#if SLIMCS_PROF
            foreach (var fi in _fixInfos) if (fi.Name != null) Prof.Funcs[fi.Entry] = (fi.Name, fi.NoInline);
#endif
            // a function's return box slot (what 4): a refs slot after every region, so CallF's save / restore of a region never touches it
            var rb = new Dictionary<LambdaInfo, int>();
            var sites = new int[_sites];
            for (int i = 0; i < sites.Length; i++) sites[i] = _tags ? _extraRef++ : _maxRef++; // call sites' spare boxes (EmitFuncCall): outside every region too
            foreach (var (pos, site) in _sitePatches) _code[pos] = sites[site];
            foreach (var info in _fixInfos)
                foreach (var (pos, what, index) in info.Fixups!)
                {
                    if (what == 4 && !rb.ContainsKey(info)) rb[info] = _tags ? _extraRef++ : _maxRef++;
                    _code[pos] = what == 0 ? info.Entry : what == 1 ? info.BusySlot : what == 2 ? info.ParamSlots[index] : what == 4 ? rb[info] : info.ResultSlot;
                }
        }

        /// <summary>
        /// A call of a declared function. The callee is known, so the call is made of ordinary instructions:
        ///   JmpIf busy, slow     the function is already running (recursion): the general call below
        ///   Mov param, arg ...   the arguments go straight into the function's parameter slots
        ///   CallGo entry, busy   push the return offset, jump
        ///   Mov dst, result
        ///   Jmp end
        /// slow: CallF            (saves the function's frame region around the call; also used when the script has try)
        /// end:
        /// </summary>
        LambdaInfo? _curFn; int _curBaseVal, _curBaseRef; // the function whose body is being compiled, and where its region starts

        const int InlineTokens = 80, InlineDepth = 5, InlineNodes = 40;
        const int InlineSites = 256; // call sites a function is inlined at, at most (each re-parses its body: compile time / code size)
        int _inlineDepth;
        (Label End, int Dst, Type Ret, int LamDepth, int Recycle)? _inlineRet; // `return` of the inlined body being compiled

        /// <summary>A small body with only plain statements (no lambdas, try, foreach, switch, nested functions, calls of itself).</summary>
        static bool BlockInlinable(FuncDeclStmt fd, out string? why)
        {
            var lam = fd.Lambda;
            why = null;
            if (IsIterator(lam)) { why = "an iterator (yield)"; return false; }
            if (lam.IsAsync) { why = "async"; return false; }
            if (lam.Block == null)
            {
                // `=> e` with calls / assignments: compiled in place like { return e; } (Parser.ReparseBody)
                if (lam.Body == null || lam.BodyStart < 0) { why = "no tokens kept (rewritten body)"; return false; }
                int nodes = 0; string? bad0 = null;
                string self0 = fd.Name.Substring(fd.Name.LastIndexOf('.') + 1);
                Walk(lam.Body, x =>
                {
                    nodes++;
                    switch (x)
                    {
                        case LambdaExpr: case SpanExpr: case RefArgExpr: bad0 ??= x.GetType().Name; break;
                        case CallExpr c when c.Callee is NameExpr cn && (cn.Name == fd.Name || cn.Name == self0): bad0 ??= "recursive"; break;
                        case CallExpr c when c.Callee is MemberExpr cm && cm.Name == self0: bad0 ??= "recursive"; break;
                    }
                });
                foreach (var p in lam.Params) if (p.Name.Contains("`")) bad0 ??= "span / out / ref parameter";
                if (nodes > InlineNodes) bad0 ??= $"{nodes} nodes (> {InlineNodes})";
                why = bad0;
                return bad0 == null;
            }
            if (lam.BlockStart < 0) { why = "no tokens kept (rewritten body)"; return false; }
            if (lam.BlockEnd - lam.BlockStart > InlineTokens) { why = $"{lam.BlockEnd - lam.BlockStart} tokens (> {InlineTokens})"; return false; }
            foreach (var p in lam.Params) if (p.Name.Contains("`")) { why = "span / out / ref parameter"; return false; }
            string self = fd.Name.Substring(fd.Name.LastIndexOf('.') + 1);
            string? bad = null;
            Walk(lam.Block, x =>
            {
                switch (x)
                {
                    case LambdaExpr: case FuncDeclStmt: case TryStmt: case ForeachStmt: case SwitchStmt: case ClassDeclStmt: case UsingStmt: case SpanExpr: case RefArgExpr: bad ??= x.GetType().Name; break;
                    // a loop: the call costs little next to it, and inlining it (with the calls in it) multiplied the compile time of
                    // functions calling each other (25 chained loop functions: 6 bodies compiled per function). The benchmarks whose
                    // code this changes (AStar, MiniJson, Png, Stb) run within +-3.5% on IL2CPP
                    case ForStmt: case WhileStmt: bad ??= "a loop"; break;
                    case CallExpr c when c.Callee is NameExpr cn && (cn.Name == fd.Name || cn.Name == self): bad ??= "recursive"; break;
                    case CallExpr c when c.Callee is MemberExpr cm && cm.Name == self: bad ??= "recursive"; break;
                }
            });
            why = bad;
            return bad == null;
        }

        /// <summary>The body of a call in place (its parameters: the argument slots, or locals when the body writes them).</summary>
        readonly HashSet<string> _inlOwn = new HashSet<string>(), _inlWritten = new HashSet<string>();
        readonly List<NameExpr> _inlNames = new List<NameExpr>();
        Action<object>? _inlScan;

        bool InlineBlockCall(CallExpr call, LambdaInfo info, System.Reflection.ParameterInfo[] ps, int[] srcs, Type ret, int dst)
        {
            var lam = info.InlineBlock!;
            if (_inlineDepth >= InlineDepth) { info.NoInline = "at a call: inlined " + InlineDepth + " deep"; return false; }
            if (call.Before != null) { info.NoInline = "at a call: out / ref arguments"; return false; }
            if (++info.InlinedAt > InlineSites) { info.NoInline = "inlined at " + InlineSites + " call sites"; return false; }
            Stmt body;
            if (lam.Block != null) body = Parser.ReparseBlock(lam);
            else
            {
                var be = Parser.ReparseBody(lam);
                var bb = new BlockStmt { Pos = be.Pos };
                bb.Body.Add(ret == TVoid ? new ExprStmt { Pos = be.Pos, E = be } : new ReturnStmt { Pos = be.Pos, Value = be });
                body = bb;
            }
            // names the body reads that are none of its own: a caller's local of that name would capture them
            // (reused: all three are read before the body is compiled, where a nested inline fills them again)
            var own = _inlOwn; own.Clear();
            var written = _inlWritten; written.Clear();
            var names = _inlNames; names.Clear();
            foreach (var p in lam.Params) own.Add(p.Name);
            Walk(body, _inlScan ??= x =>
            {
                if (x is DeclStmt d) foreach (var v in d.Vars) _inlOwn.Add(v.Name);
                if (x is AssignExpr { Target: NameExpr an }) _inlWritten.Add(an.Name);
                if (x is UnaryExpr { Op: "++" or "--", Operand: NameExpr un }) _inlWritten.Add(un.Name);
                if (x is NameExpr nx) _inlNames.Add(nx);
            });
            var inPlace = InPlaceNames(body, _mutating); // p.X = v on a value struct parameter changes the parameter's own copy
            string? clash = null;
            foreach (var x in names)
            {
                var n = x;
                if (own.Contains(n.Name) || n.Name == "this") continue;
                // (a local function called in the function it is declared in: the name is that same variable)
                if (_locals.TryGetValue(n.Name, out var l)) { if (_lamDepth > 0 && l.LamDepth == _lamDepth && !(info.DeclIn != null && ReferenceEquals(info.DeclIn, _curFn))) clash ??= n.Name + " (a caller's local of that name)"; }
                else if (!_globals.ContainsKey(n.Name) && ResolveType(n.Name) == null && !IsNamespace(n.Name)) clash ??= n.Name + " (not declared yet)"; // declared later (a static below): call it
                if (clash != null) break;
            }
            if (clash != null) { info.NoInline = "at a call: name " + clash; return false; }
            // the body's locals go above the temps in use (the caller's expression keeps them)
            var saved = (_localVal, _localRef, _val, _ref);
            _localVal = _val; _localRef = _ref;
            _envs.Add(null); // its locals are not the caller's captured variables (their slots are given back below)
            int mark = PushScope();
            for (int i = 0; i < ps.Length; i++)
            {
                var pt = info.SigParams?[i] ?? ps[i].ParameterType;
                if (!written.Contains(lam.Params[i].Name) && !(inPlace.Contains(lam.Params[i].Name) && pt is ScriptClassType { Class: { Value: { } } })) { Alias(lam.Params[i].Name, pt, srcs[i], EnumTag(lam.Params[i].TypeName)); continue; }
                var l = Declare(lam.Params[i].Name, pt, call.Pos);
                l.Enum ??= EnumTag(lam.Params[i].TypeName);
                EmitMove(l.Slot, srcs[i], pt);
            }
            EndStatement();
            var savedRet = _inlineRet;
            var end = new Label();
            _inlineRet = (end, dst, ret, _lamDepth, _recycle);
            int savedRecycle = _recycle; _recycle = -1; // only the returned value may take the reusable box
            _inlineDepth++;
            bool savedChecked = _checked; _checked = false; // (a function's body is not in its caller's checked context)
            try { Statement(body); }
            finally { _inlineDepth--; _inlineRet = savedRet; _recycle = savedRecycle; _checked = savedChecked; }
            _recycle = -1;
            Mark(end);
            _lastInc = _lastMov = -1;
            PopScope(mark);
            EndInstance();
            (_localVal, _localRef, _val, _ref) = saved;
            return true;
        }

        readonly List<(int Pos, int Site)> _sitePatches = new List<(int, int)>(); // code words that get a call site's spare box slot (ApplyFixups)
        int _sites;

        /// <summary>
        /// F(new T(..), ..) with T a boxed script struct and F a script function without lambdas: the argument is made in a
        /// box kept for this call site (RenewS takes it, the slot is empty while the call runs: a recursive run of this site
        /// makes its own), and the box goes back after the call (F keeps no reference: it copies what it stores or returns).
        /// </summary>
        void EmitFuncCall(CallExpr call, int dst)
        {
            var info0 = call.Func!;
            List<(int Site, int Tmp)>? back = null;
            if (!info0.HasLambdas && info0.SpanAt == null && info0.RefAt == null)
                for (int i = 0; i < call.Args.Count; i++)
                {
                    var a = call.Args[i];
                    if (a is NewExpr { ScriptCtor: { } } && IsScriptStruct(a.Type))
                    {
                        bool earlierPure = true;
                        for (int j = 0; j < i; j++) if (!NoEffects(call.Args[j]) && !(call.Args[j] is HoleExpr)) earlierPure = false;
                        if (!earlierPure) break; // (made first: the arguments before it must not care)
                        int site = _sites++, tmp = Temp(a.Type!);
                        int saved = _recycle; _recycle = -10 - site;
                        try { IntoAs(a, tmp, a.Type!); } finally { _recycle = saved; }
                        (back ??= new List<(int, int)>()).Add((site, tmp));
                        Snap(call);
                        call.Args[i] = new HoleExpr { Pos = a.Pos, Type = a.Type, Slot = tmp };
                    }
                }
            EmitFuncCallCore(call, dst);
            if (back != null)
                foreach (var (site, tmp) in back)
                {
                    _code.Add(Op.MovRef); _sitePatches.Add((_code.Count, site)); _code.Add(0); _code.Add(tmp);
                    _lastInc = _lastMov = -1;
                }
        }

        void EmitFuncCallCore(CallExpr call, int dst)
        {
            var info = call.Func!;
            var inv = (System.Reflection.MethodInfo)call.Method!;
            var ps = Params(inv);
            var ret = info.SigRet ?? inv.ReturnType;
            var srcs = new int[ps.Length];
            int recycle = _recycle; _recycle = -1; // for the result (an inlined body's), not the arguments
            for (int i = 0; i < ps.Length; i++) srcs[i] = AnyAs(call.Args[i], info.SigParams?[i] ?? ps[i].ParameterType);
            _recycle = recycle;
            bool hasRet = ret != TVoid;
            if (hasRet && dst < 0) dst = Temp(ret);
            if (info.InlineBlock != null && InlineBlockCall(call, info, ps, srcs, ret, hasRet ? dst : -1)) return;
            if (info.InlineLam is LambdaExpr il && hasRet)
            {
                // the body in place: the parameters are other names for the argument slots (the body only reads them)
                var body = Parser.ReparseBody(il);
                int mark = PushScope();
                for (int i = 0; i < ps.Length; i++) Alias(il.Params[i].Name, info.SigParams?[i] ?? ps[i].ParameterType, srcs[i], EnumTag(il.Params[i].TypeName));
                bool savedChecked = _checked; _checked = false;
                try { IntoAs(body, dst, ret); } finally { _checked = savedChecked; }
                PopAliases(mark);
                return;
            }
            var slow = new Label();
            var end = new Label();
            _lastInc = _lastMov = -1;
            if ((_recycle >= 0 || _recycle == -2) && hasRet && IsScriptStruct(ret))
            {
                // the callee's `return new T(..)` may make its value in this box (its return box slot; RenewS there clears it)
                _code.Add(Op.MovRef); Fix(info, 4);
                if (_recycle >= 0) _code.Add(_recycle);
                else { Fix(_curFn!, 4); _code.Add(Op.ConstRef); Fix(_curFn!, 4); _code.Add(PoolIndex(null)); } // passed on: ours is then empty
                _recycle = -1;
            }

            _busyJumps.Add(_code.Count);
            _code.Add(Op.JmpIf); Fix(info, 1); slow.Patches.Add(_code.Count); _code.Add(0);
            for (int i = 0; i < ps.Length; i++)
            {
                var pt = ps[i].ParameterType;
                int mop = MoveOp(pt);
                // two same-size argument moves in one op (Mov2 / Mov4x2 / Mov12x2)
                if (i + 1 < ps.Length && Mov2Of(mop) >= 0 && MoveOp(ps[i + 1].ParameterType) == mop)
                {
                    _code.Add(Mov2Of(mop)); Fix(info, 2, i); _code.Add(srcs[i]); Fix(info, 2, i + 1); _code.Add(srcs[i + 1]);
                    i++;
                    continue;
                }
                _code.Add(mop); Fix(info, 2, i); _code.Add(srcs[i]);
                if (mop == Op.MovBytes) _code.Add(SlimBindings.SizeOf(pt));
            }
            _code.Add(Op.CallGo); Fix(info, 0); Fix(info, 1);
            _barrier = _code.Count; // the callee returns here
            int rop = hasRet ? MoveOp(ret) : -1;
            int fused = rop == Op.Mov4 ? Op.MovJmp4 : rop == Op.Mov ? Op.MovJmp : rop == Op.Mov12 ? Op.MovJmp12 : rop == Op.MovRef ? Op.MovJmpRef : -1;
            if (fused >= 0)
            {
                // Mov dst result + Jmp end in one op
                _code.Add(fused); _code.Add(dst); Fix(info, 3); end.Patches.Add(_code.Count); _code.Add(0);
            }
            else
            {
                if (hasRet)
                {
                    _code.Add(rop); _code.Add(dst); Fix(info, 3);
                    if (rop == Op.MovBytes) _code.Add(SlimBindings.SizeOf(ret));
                }
                EmitJump(Op.Jmp, end);
            }

            Mark(slow);
            _code.Add(Op.CallF); _code.Add(PoolIndex(info)); _code.Add(hasRet ? KindCode(ret) : 0); _code.Add(hasRet ? dst : 0); _code.Add(ps.Length);
            for (int i = 0; i < ps.Length; i++) { _code.Add(KindCode(ps[i].ParameterType)); _code.Add(srcs[i]); }
            // a call of the function being compiled (recursion): only the slots in use here hold anything the code after the
            // call reads (slots are given out stack-wise: everything above _val / _ref is free): the ends of those (a slot,
            // CallFunction takes the region's start off). Else -1: the whole region
            bool self = info == _curFn;
            _code.Add(self ? _val : -1); _code.Add(self ? _ref : -1);
            _lastInc = _lastMov = -1;
            Mark(end);
        }

        /// <summary>The move instruction for a value of type t (operands: dst src, plus the size for a struct).</summary>
        static int MoveOp(Type t) =>
            IsRef(t) ? Op.MovRef : IsStruct(t) ? (SlimBindings.SizeOf(t) == 12 ? Op.Mov12 : Op.MovBytes) : Is32(t) ? Op.Mov4 : Op.Mov;

        /// <summary>Script classes of a statement list: their types first (members may name any of them), then the field layouts.</summary>
        readonly Dictionary<ScriptClassType, List<string>> _classBases = new Dictionary<ScriptClassType, List<string>>();

        void DeclareClasses(List<Stmt> stmts)
        {
            foreach (var s in stmts)
                if (s is EnumDeclStmt ed) { _enumNames.Add(ed.Name); TypeNamesChanged(); if (ed.Values != null) _enumTables[ed.Name] = EnumTable(ed.Values); }
                else if (s is TypeAliasStmt ta) { _typeAliases[ta.Name] = ta.AliasOf; TypeNamesChanged(); if (ta.Defaults != null) _delegateDefaults[ta.Name] = ta.Defaults; }
            foreach (var s in stmts)
                if (s is ClassDeclStmt cd)
                {
                    if (cd.Type != null && _classes.TryGetValue(cd.Name, out var known) && ReferenceEquals(known, cd.Type)) continue; // hoisted again
                    if (_classes.ContainsKey(cd.Name)) throw new SlimCsException($"クラス '{cd.Name}' は既にあります", cd.Pos); // (a host type of the same name is hidden)
                    // the type made by an earlier compile pass is kept: types resolved then stay cached in the AST
                    if (cd.Type == null) { var st0 = new ScriptType(cd.Name); st0.StaticType = cd.Type = new ScriptClassType(st0); }
                    cd.Type.Class.IsStruct = cd.IsStruct;
                    _classBases[cd.Type] = cd.Bases;
                    _classes[cd.Name] = cd.Type; TypeNamesChanged();
                    _classList.Add(cd.Type.Class);
                }
            var decls = new Dictionary<string, ClassDeclStmt>();
            foreach (var s in stmts) if (s is ClassDeclStmt c0) decls[c0.Name] = c0;
            foreach (var s in stmts)
                if (s is ClassDeclStmt cb && cb.BaseClass != null)
                {
                    if (!_classes.TryGetValue(cb.BaseClass, out var bt)) throw new SlimCsException($"基底クラス '{cb.BaseClass}' がありません", cb.Pos);
                    cb.Type!.Class.Base = bt.Class;
                }
            foreach (var s in stmts) if (s is ClassDeclStmt ci) ci.Type!.Class.IsInterface = ci.IsInterface;
            foreach (var s in stmts)
                if (s is ClassDeclStmt ci && ci.Type!.Class.Interfaces == null) // (kept from the first pass)
                    foreach (var b in ci.Bases)
                    {
                        if (b == ci.BaseClass) continue;
                        if (_classes.TryGetValue(b, out var it)) { if (it.Class.IsInterface) (ci.Type.Class.Interfaces ??= new List<ScriptType>()).Add(it.Class); continue; }
                        Type? ht = null;
                        try { ht = ResolveType(b); } catch (SlimCsException) { }
                        if (ht != null && ht.IsInterface) (ci.Type.Class.HostInterfaces ??= new List<Type>()).Add(ScriptTypes.Erase(ht));
                    }
            foreach (var s in stmts) if (s is ClassDeclStmt rd) SetUpRelays(rd);
            foreach (var s in stmts) if (s is ClassDeclStmt vd) DeclareValueStruct(vd);
            var laid = new HashSet<ClassDeclStmt>();
            foreach (var s in stmts)
                if (s is ClassDeclStmt cd) LayOut(cd, decls, laid);
        }

        /// <summary>
        /// Host types the class lists that have a relay (SlimScript.AddRelay): a hidden field `relayK each, and the constructors
        /// start by making the relays (`: base(args)` of a host base: the first relay's factory gets args). Done once per tree
        /// (the second pass binds the same one).
        /// </summary>
        void SetUpRelays(ClassDeclStmt cd)
        {
            var st = cd.Type!.Class;
            bool hostCall = false;
            foreach (var (mn, mf) in cd.Methods)
                if (mn == ".ctor" && mf.Lambda.Block is BlockStmt cb && HostBaseCall(cb) >= 0) hostCall = true;
            if (cd.RelaysDone) return;
            var own = new List<(Type, string, int)>();
            foreach (var b in cd.Bases)
            {
                if (b == cd.BaseClass || _classes.ContainsKey(b)) continue;
                Type? ht = null;
                try { ht = ResolveType(b); } catch (SlimCsException) { }
                if (ht != null && (_engine != null ? _engine.RelayOf(ht) : SlimScript.BuiltinRelayOf(ht)) is { } rel) own.Add((rel.Relay, "`relay" + own.Count, rel.Id)); // (the field: the relay's type)
                else if (ht == typeof(Exception)) own.Add((typeof(ScriptExceptionRelay), "`relay" + own.Count, ScriptExceptionRelay.Id)); // (built in: no engine needed)
            }
            if (own.Count == 0)
            {
                if (hostCall) throw new SlimCsException($"{cd.Bases[0]} の中継クラスが登録されていません (SlimScript.AddRelay<TBase, TRelay>、ジェネリックなら AddRelay(typeof(TBase<>), typeof(TRelay<>)))", cd.Pos);
                return;
            }
            cd.RelaysDone = true;
            st.OwnRelays = new List<(Type, string)>();
            foreach (var (ht, f, _) in own) { st.OwnRelays.Add((ht, f)); cd.Fields.Add((null, ht, f, cd.Pos)); }
            foreach (var (mn, mf) in cd.Methods)
            {
                if (mn != ".ctor" || !(mf.Lambda.Block is BlockStmt b)) continue;
                bool chained = false; // `: this(..)`: the other constructor makes them
                foreach (var x in b.Body) if (x is ExprStmt { E: CallExpr { HasThis: true, Callee: NameExpr cn } } && cn.Name == cd.Name + "..ctor") chained = true;
                if (chained) continue;
                int at = HostBaseCall(b);
                var args = at >= 0 ? ((CallExpr)((ExprStmt)b.Body[at]).E).Args : new List<Expr>();
                if (at >= 0) b.Body.RemoveAt(at); else at = 0;
                for (int i = 0; i < own.Count; i++)
                {
                    var (ht, f, id) = own[i];
                    int pos = mf.Pos;
                    var arr = new NewArrayExpr { Pos = pos, ElemTypeName = "object", Init = new List<Expr>() };
                    if (i == 0) arr.Init.AddRange(args);
                    var make = new CallExpr { Pos = pos, Callee = new MemberExpr { Pos = pos, Target = new NameExpr { Pos = pos, Name = "SlimCs.ScriptRelays" }, Name = "Make" },
                        Args = { new LitExpr { Pos = pos, Value = id, Type = typeof(int) }, new NameExpr { Pos = pos, Name = "this" }, arr } };
                    var set = new AssignExpr { Pos = pos, Op = "=", Target = new MemberExpr { Pos = pos, Target = new NameExpr { Pos = pos, Name = "this" }, Name = f }, Value = new CastExpr { Pos = pos, To = ht, Operand = make } };
                    b.Body.Insert(at + i, new ExprStmt { Pos = pos, E = set });
                }
                mf.Lambda.BlockStart = mf.Lambda.BlockEnd = -1; // (a re-parse for inlining would lose them)
            }
        }

        /// <summary>The index of the `: base(args)` of a host base in a constructor's body (Parser), or -1.</summary>
        static int HostBaseCall(BlockStmt b)
        {
            for (int i = 0; i < b.Body.Count; i++) if (b.Body[i] is ExprStmt { E: CallExpr { Callee: NameExpr { Name: "`hostbase" } } }) return i;
            return -1;
        }

        /// <summary>
        /// A struct whose fields are all numbers / bools / enums (at most 64 bytes, no base / interfaces, no method but the
        /// constructors changes `this`): held as its bytes in a BitsN (value slots, BitsN[] arrays, copies are moves). Its
        /// constructors become functions returning `this` (a zero value passed in).
        /// </summary>
        void DeclareValueStruct(ClassDeclStmt cd)
        {
            var st = cd.Type!.Class;
            if (!cd.IsStruct || st.Value != null || st.Methods.Length > 0 || cd.BaseClass != null || cd.Bases.Count > 0) return;
            if (Environment.GetEnvironmentVariable("SLIMCS_NOVALUE") == "1") return;
            var types = new List<Type>();
            foreach (var (tn, t0, name, pos) in cd.Fields)
            {
                Type? t = t0;
                try { t ??= ResolveType(tn!); } catch (SlimCsException) { return; }
                if (t == null || !(Num(t) > 0 || t == TBool || t.IsEnum)) return;
                types.Add(t);
            }
            foreach (var (mn, mf) in cd.Methods)
                if (mn != ".ctor" && InPlaceNames((object?)mf.Lambda.Block ?? mf.Lambda.Body, _mutating).Contains("this")) return;
            // the C# layout: each field at a multiple of its size, the whole a multiple of the largest
            int off = 0, align = 1;
            var offs = new int[types.Count];
            for (int i = 0; i < types.Count; i++)
            {
                var u = Under(types[i]);
                int size = u == TBool ? 1 : Num(u) switch { 1 or 2 => 1, 3 or 4 or 5 => 2, 6 or 7 or 10 => 4, _ => 8 };
                off = (off + size - 1) / size * size;
                offs[i] = off; off += size; align = Math.Max(align, size);
            }
            int total = Math.Max(1, (off + align - 1) / align * align);
            var bits = BitsTypes.For(total);
            if (bits == null) return;
            cd.Type.HoldAs(bits);
            for (int i = 0; i < types.Count; i++)
            {
                var (_, _, name, pos) = cd.Fields[i];
                if (st.Fields.ContainsKey(name)) throw new SlimCsException($"フィールド '{name}' は既にあります", pos);
                st.Fields[name] = new ScriptField { Name = name, Type = types[i], Runtime = types[i], Offset = offs[i], Inline = true };
            }
            foreach (var (mn, mf) in cd.Methods)
            {
                if (mn != ".ctor") continue;
                // void .ctor(this, ..) -> P .ctor(this, ..) { ..; return this; }  (`: this(..)`: this = P..ctor(this, ..))
                mf.IsVoid = false; mf.ReturnType = cd.Type; mf.ReturnTypeName = null;
                var lam = mf.Lambda;
                if (lam.Block == null) { var b = new BlockStmt { Pos = lam.Pos }; if (lam.Body != null) b.Body.Add(new ExprStmt { Pos = lam.Body.Pos, E = lam.Body }); lam.Block = b; lam.Body = null; lam.BodyStart = -1; }
                ThisReturns(lam.Block);
                ((BlockStmt)lam.Block).Body.Add(new ReturnStmt { Pos = lam.Pos, Value = new NameExpr { Pos = lam.Pos, Name = "this" } });
                lam.BlockStart = lam.BlockEnd = -1; // not re-parsed for inlining (the parse would lose the rewrite)
            }
        }

        static void ThisReturns(Stmt s)
        {
            Walk(s, x =>
            {
                if (x is ReturnStmt { Value: null } r) r.Value = new NameExpr { Pos = r.Pos, Name = "this" };
                if (x is BlockStmt b)
                    for (int i = 0; i < b.Body.Count; i++)
                        if (b.Body[i] is ExprStmt { E: CallExpr { HasThis: true, Callee: NameExpr cn } cc } es && cn.Name.EndsWith("..ctor", System.StringComparison.Ordinal))
                            es.E = new AssignExpr { Pos = es.Pos, Op = "=", Target = new NameExpr { Pos = es.Pos, Name = "this" }, Value = cc };
            });
        }

        void LayOut(ClassDeclStmt cd, Dictionary<string, ClassDeclStmt> decls, HashSet<ClassDeclStmt> laid)
        {
                {
                    if (!laid.Add(cd)) return;
                    var st = cd.Type!.Class;
                    if (st.Methods.Length > 0) return; // laid out already
                    // the first fields go into the object itself (ScriptObject.R0..R3 / V0..V3), the rest into RX / VX
                    int val = 0, refs = 0, valX = 0, refsX = 0;
                    if (st.Base != null)
                    {
                        // the base's fields first, at the same places (a derived object passes as a base one)
                        if (decls.TryGetValue(cd.BaseClass!, out var bd)) LayOut(bd, decls, laid);
                        var bs = st.Base;
                        foreach (var kv in bs.Fields) st.Fields[kv.Key] = kv.Value;
                        foreach (var kv in bs.Props) st.Props[kv.Key] = kv.Value;
                        if (bs.StructFields != null) st.StructFields = new List<(ScriptField, ScriptType)>(bs.StructFields);
                        val = bs.InlineValUsed; refs = bs.InlineRefsUsed; valX = bs.ValBytes; refsX = bs.RefCount;
                    }
                    foreach (var (tn, t0, name, pos) in st.Value != null ? new List<(string?, Type?, string, int)>() : cd.Fields) // (a value struct's: DeclareValueStruct)
                    {
                        var t = t0 ?? ResolveTypeOrThrow(tn!, pos);
                        // a base's field of that name is hidden (a new place; the base's methods keep using theirs)
                        if (st.Fields.TryGetValue(name, out var same) && !(st.Base != null && st.Base.Fields.TryGetValue(name, out var bf) && ReferenceEquals(bf, same)))
                            throw new SlimCsException($"フィールド '{name}' は既にあります", pos);
                        var rt = ScriptTypes.Erase(t);
                        if (!IsSupported(rt)) throw new SlimCsException($"型 '{t}' は使えません", pos);
                        var f = new ScriptField { Name = name, Type = t, Runtime = rt, IsRef = IsRef(t), Enum = EnumTag(tn) };
                        if (t is ScriptClassType fst && fst.Class.IsStruct && fst.Class.Value == null) (st.StructFields ??= new List<(ScriptField, ScriptType)>()).Add((f, fst.Class));
                        if (f.IsRef)
                        {
                            f.Inline = refs < ScriptObject.InlineRefs;
                            f.Offset = f.Inline ? refs++ : refsX++;
                        }
                        else
                        {
                            int size = (SlotBytes(t) + 7) & ~7;
                            f.Inline = val + size <= ScriptObject.InlineBytes;
                            if (f.Inline) { f.Offset = val; val += size; } else { f.Offset = valX; valX += size; }
                        }
                        st.Fields[name] = f;
                    }
                    st.ValBytes = valX; st.RefCount = refsX; st.InlineValUsed = val; st.InlineRefsUsed = refs;
                    foreach (var (tn, t0, name, get, set, pos) in cd.Props)
                    {
                        if (st.Fields.ContainsKey(name) || st.Props.ContainsKey(name) && !(st.Base?.Props.ContainsKey(name) == true)) throw new SlimCsException($"メンバー '{name}' は既にあります", pos);
                        st.Props[name] = new ScriptProp { Name = name, Type = t0 ?? ResolveTypeOrThrow(tn!, pos), Get = get, Set = set };
                    }
                    int nCtors = 0;
                    foreach (var (mn, _) in cd.Methods) if (mn == ".ctor") nCtors++;
                    st.InlineCtor = nCtors == 1 && st.Base == null ? SimpleCtor(cd.Methods[0].Func.Lambda, st) : null;
                    // each constructor's own expansion (overloads: the one the call picks, Compiler.IntoNew)
                    if (st.Base == null) foreach (var (mn, mf) in cd.Methods) if (mn == ".ctor") mf.InlineCtor = SimpleCtor(mf.Lambda, st);
                    st.Methods = new Delegate?[cd.Methods.Count];
                    st.DeclNames = new string[cd.Methods.Count];
                    for (int i = 0; i < cd.Methods.Count; i++) st.DeclNames[i] = cd.Methods[i].Name;
                    foreach (var (mn, mf) in cd.Methods) if (mf.IsVirtual) st.Virtuals.Add(mn);
                    for (int i = 0; i < cd.Methods.Count; i++)
                    {
                        if (st.Fields.ContainsKey(cd.Methods[i].Name))
                            throw new SlimCsException($"メンバー '{cd.Methods[i].Name}' は既にあります", cd.Methods[i].Func.Pos);
                        if (!st.MethodIndex.ContainsKey(cd.Methods[i].Name)) st.MethodIndex[cd.Methods[i].Name] = i; // overloads: Compiler.PickScriptOverload
                        if (cd.Methods[i].Name == ".ctor") st.CtorIndexes.Add(i);
                    }
                }
        }

        /// <summary>The constructor as field stores when its body is only `this.F = parameter / literal;` (else null).</summary>
        static List<(ScriptField, int, object?)>? SimpleCtor(LambdaExpr lam, ScriptType st)
        {
            if (lam.Block is not BlockStmt b) return null;
            var r = new List<(ScriptField, int, object?)>();
            foreach (var s in b.Body)
            {
                if (st.Value != null && s is ReturnStmt { Value: NameExpr { Name: "this" } } && ReferenceEquals(s, b.Body[b.Body.Count - 1])) break; // a value struct's (DeclareValueStruct)
                if (s is not ExprStmt { E: AssignExpr { Op: "=", Compound: null, Target: MemberExpr { Target: NameExpr { Name: "this" }, Name: var fname }, Value: var v } }) return null;
                if (!st.Fields.TryGetValue(fname, out var f)) return null;
                if (v is LitExpr lit) { r.Add((f, -1, lit.Value)); continue; }
                if (v is not NameExpr pn) return null;
                int k = -1;
                for (int i = 1; i < lam.Params.Count; i++) if (lam.Params[i].Name == pn.Name) k = i - 1;
                if (k < 0) return null;
                r.Add((f, k, null));
            }
            return r;
        }

        /// <summary>e only reads its parameters (and their members / elements): no call, assignment, lambda or outside name.</summary>
        static bool Inlinable(Expr e, HashSet<string> ps) => e switch
        {
            LitExpr => true,
            NameExpr n => ps.Contains(n.Name),
            MemberExpr m => Inlinable(m.Target, ps),
            UnaryExpr u => u.Op != "++" && u.Op != "--" && Inlinable(u.Operand, ps),
            BinaryExpr b => Inlinable(b.Left, ps) && Inlinable(b.Right, ps),
            CondExpr c => Inlinable(c.Cond, ps) && Inlinable(c.Then, ps) && Inlinable(c.Else, ps),
            CastExpr c => Inlinable(c.Operand, ps),
            IndexExpr ix => Inlinable(ix.Target, ps) && ix.Args.TrueForAll(a => Inlinable(a, ps)),
            // new T(a, b) { F = v }: FakePtr's operator + (the constructor runs once, as in the call)
            NewExpr ne => ne.Args.TrueForAll(a => Inlinable(a, ps)) && (ne.Init == null || ne.Init.TrueForAll(x => x is AssignExpr { Op: "=", Target: MemberExpr { Target: HoleExpr } } ia && Inlinable(ia.Value, ps))),
            _ => false,
        };

        void FuncDecl(FuncDeclStmt fd)
        {
            if (fd.Info == null) Hoist(fd); // not in a statement list (the body of an if, ...)
            _code[fd.Patch] = CompileLambda(fd.Lambda, fd.Info!);
        }
    }
}
