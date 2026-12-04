using System;
using System.Collections.Generic;

namespace SlimCs
{
    /// <summary>Storage class of a value: which slot array and which width.</summary>
    internal enum Kind { I32, I64, F32, F64, Ref, Struct }

    /// <summary>Binds and compiles an AST to register bytecode in a single pass.</summary>
    internal sealed partial class Compiler
    {
        static readonly Type TInt = typeof(int), TLong = typeof(long), TFloat = typeof(float), TDouble = typeof(double),
            TBool = typeof(bool), TChar = typeof(char), TString = typeof(string), TNull = typeof(NullType),
            TByte = typeof(byte), TSByte = typeof(sbyte), TShort = typeof(short), TUShort = typeof(ushort), TUInt = typeof(uint), TULong = typeof(ulong);

        readonly List<int> _code = new List<int>(256);
        readonly List<object?> _pool = new List<object?>();
        readonly Dictionary<object, int> _poolIndex = new Dictionary<object, int>(); // _pool's entries (PoolIndex: List.IndexOf was 7% of a large compile)
        int _poolNull = -1;
        readonly Dictionary<string, Local> _locals = new Dictionary<string, Local>();
        readonly List<string> _scopeNames = new List<string>();
        List<(Label Break, Label Continue, int Fin)> _loops = new List<(Label, Label, int)>(); // Fin: finally depth at the loop
        List<(Label Fin, int Ret)> _fins = new List<(Label, int)>();    // enclosing finally subroutines (innermost last)
        List<int> _catchEx = new List<int>();                           // exception slots of enclosing catch blocks (for `throw;`)
        readonly List<EhEntry> _eh = new List<EhEntry>();
        int _owner;                                                     // entry offset of the code body being compiled (0 / lambda)
        bool _ehOps;                                                    // emitted an ExecEh-only instruction (throw outside any try)

        // slot 0 of each array is the result slot
        // value slots are byte offsets into the frame (8-byte aligned); ref slots are indices into refs[]
        int _localVal = 8, _localRef = 1; // tops of locals
        int _val = 8, _ref = 1;           // tops including temps
        int _maxVal = 8, _maxRef = 1;

        Type? _result;      // result type, null = infer (Run)
        bool _void;
        bool _sawVoidReturn;
        Label _end = new Label();
        int _resVal, _resRef; // where `return` writes (0 for the script; a lambda has its own slots)

        // lambdas get frame regions above everything the script itself uses (pass 1 measures that: _outerMax*)
        int _lamDepth;
        int _outerMaxVal, _outerMaxRef;
        int _lamVal = -1, _lamRef = -1; // next free lambda region at the current level (pass 2)
        // own size of each lambda (pre-order), measured in pass 1 so pass 2 can place nested lambdas after their parent's own slots
        List<(int Val, int Ref)> _lamSizes = new List<(int, int)>();
        List<(int Val, int Ref)>? _lamSizesIn;

        sealed class Label
        {
            public int Pos = -1;
            public readonly List<int> Patches = new List<int>();
        }

        // value-type literals live in read-only slots [1, 1 + constCount), initialized when a frame is created
        readonly Dictionary<long, int> _consts;
        readonly bool _final;

        // bytes reserved at offset 0 for the result (Run(): room for small structs)
        readonly int _resBytes;

        Compiler(Type? result, bool isVoid, Dictionary<long, int>? consts, bool tags)
        {
            _result = result;
            _void = isVoid;
            _final = consts != null;
            _tags = tags;
            _consts = consts ?? new Dictionary<long, int>();
            _resBytes = result != null ? Math.Max(8, SlotBytes(result)) : isVoid ? 8 : 64;
            _localVal = _val = _maxVal = _outerMaxVal = tags ? TagV(RTop) : _resBytes + (_final ? 8 * _consts.Count : 0);
            _outerMaxRef = 1;
            if (tags) _localRef = _ref = _maxRef = _outerMaxRef = TagR(RTop);
        }

        public static ScriptProgram Compile(SlimScript? engine, string source, string[] paramNames, Type[] paramTypes, Type? result, bool isVoid)
            => ScriptBuilder.Compile(engine, source, paramNames, paramTypes, result, isVoid);

        /// <summary>The tokens of the sources (ending with Eof) and where their lines start (the sources are not kept).</summary>
        public static ScriptProgram Compile(SlimScript? engine, List<Token> tokens, SourceMap map, string[] paramNames, Type[] paramTypes, Type? result, bool isVoid)
        {
            try { return Compile2(engine, tokens, map, paramNames, paramTypes, result, isVoid); }
            catch (SlimCsException e) when (e.Line == 0) { throw map.At(e.Position, e.Text, e); } // (the inner exception keeps where it was thrown)
        }

        /// <summary>The first call of `var f = x => ...` tells the parameter types: the compile starts over with them.</summary>
        sealed class LambdaHint : Exception
        {
            public readonly int Pos; public readonly Type[] Types;
            public LambdaHint(int pos, Type[] types) { Pos = pos; Types = types; }
        }

        Dictionary<int, Type[]> _hints = null!;

        static ScriptProgram Compile2(SlimScript? engine, List<Token> tokens, SourceMap map, string[] paramNames, Type[] paramTypes, Type? result, bool isVoid)
        {
            var hints = new Dictionary<int, Type[]>();
            var used = new List<string>();
            var pre = Parser.Prepare(tokens, engine?.Globals, used); // lexed and scanned once for every parse below
            for (;;)
            {
                try { return Compile3(engine, map, tokens[tokens.Count - 1].Pos, pre, used, paramNames, paramTypes, result, isVoid, hints); }
                catch (LambdaHint h)
                {
                    if (hints.ContainsKey(h.Pos)) throw new SlimCsException("ラムダの引数の型が決まりません", h.Pos);
                    hints[h.Pos] = h.Types;
                }
            }
        }

        /// <summary>
        /// The result type of a script that does not declare one: the type all its results share (every `return` and every
        /// expression statement that can be the last one evaluated), or object when they differ (each is boxed as its own type).
        /// </summary>
        static Type? DecideResult(List<Type> types)
        {
            Type? one = null;
            bool sawNull = false;
            foreach (var t in types)
            {
                if (t == TNull) { sawNull = true; continue; }
                if (one == null) one = t;
                else if (one != t) return typeof(object);
            }
            if (one == null) return sawNull ? typeof(object) : null;
            if (one == TVoid) return sawNull ? typeof(object) : null;
            if (sawNull && !IsRef(one)) return typeof(object);
            if (!IsRef(one) && SlotBytes(one) > 64) return typeof(object);
            return one;
        }

        // rewrites of the parsed tree that pass 2 must not see (it binds the same tree again): run backwards before pass 2.
        // A rewrite that pass 2 leaves alone (it checks for its own result: DeclareValueStruct, LayOut) needs none.
        // pass 1's rewrites of the tree, undone before pass 2 (newest first). Records, not closures: a lambda capturing a
        // parameter made its closure object on every call of the method, rewrite or not (Bind* run for every node)
        enum UndoKind : byte { AssignTarget, AssignValue, CastOperand, BinaryLeft, BinaryRight, MemberTarget, MemberName, NameName, FuncName, ListItem, CondThen, CondElse }
        struct UndoRec { public object Node; public object? Old; public int Index; public UndoKind Kind; }
        List<UndoRec>? _undo;
        void Undo(UndoKind kind, object node, object? old, int index = 0)
        {
            if (!_tags) (_undo ??= TakeSpareUndo()).Add(new UndoRec { Kind = kind, Node = node, Old = old, Index = index }); // (one pass: no pass 2 to undo them for)
        }

        // the undo list of the last compile on this thread, kept for the next (it grew to the size of a big script's rewrites)
        [ThreadStatic] static List<UndoRec>? _spareUndo;
        static List<UndoRec> TakeSpareUndo() { var l = _spareUndo ?? new List<UndoRec>(); _spareUndo = null; return l; }

        static void Apply(UndoRec r)
        {
            switch (r.Kind)
            {
                case UndoKind.AssignTarget: ((AssignExpr)r.Node).Target = (Expr)r.Old!; break;
                case UndoKind.AssignValue: ((AssignExpr)r.Node).Value = (Expr)r.Old!; break;
                case UndoKind.CondThen: ((CondExpr)r.Node).Then = (Expr)r.Old!; break;
                case UndoKind.CondElse: ((CondExpr)r.Node).Else = (Expr)r.Old!; break;
                case UndoKind.CastOperand: ((CastExpr)r.Node).Operand = (Expr)r.Old!; break;
                case UndoKind.BinaryLeft: ((BinaryExpr)r.Node).Left = (Expr)r.Old!; break;
                case UndoKind.BinaryRight: ((BinaryExpr)r.Node).Right = (Expr)r.Old!; break;
                case UndoKind.MemberTarget: ((MemberExpr)r.Node).Target = (Expr)r.Old!; break;
                case UndoKind.MemberName: ((MemberExpr)r.Node).Name = (string)r.Old!; break;
                case UndoKind.NameName: ((NameExpr)r.Node).Name = (string)r.Old!; break;
                case UndoKind.FuncName: ((FuncDeclStmt)r.Node).Name = (string)r.Old!; break;
                case UndoKind.ListItem: ((List<Expr>)r.Node)[r.Index] = (Expr)r.Old!; break;
            }
        }

        [ThreadStatic] static bool OnePass; // a one-pass compile is running: no pass 2 binds its tree again (Snap, Undo)

        static readonly bool VerifyReuse = Environment.GetEnvironmentVariable("SLIMCS_VERIFY_REUSE") == "1";

        /// <summary>Keeps a call's arguments and callee as parsed before the binder first rewrites them (ResetBinding puts them back).</summary>
        internal static void Snap(CallExpr c)
        {
            if (c.OrigArgs != null || OnePass) return;
            c.OrigArgs = new List<Expr>(c.Args); c.OrigCallee = c.Callee; c.OrigHasThis = c.HasThis;
        }

        /// <summary>Clears what pass 1's binder wrote into a node that pass 2 must decide again (slots, locals, functions).</summary>
        /// <summary>
        /// f on n and every expression / statement below it, pre-order in field order (nested lambdas / local functions too).
        /// A stack of its own (no recursion: a deep expression does not overflow the thread's stack).
        /// </summary>
        // Walk's stacks, reused (a walk inside a walk's callback takes the next one): a compile walks the tree many times
        [ThreadStatic] static List<List<object>>? _walkStacks;
        [ThreadStatic] static int _walkDepth;

        internal static void Walk(object n, Action<object> f)
        {
            var pool = _walkStacks ??= new List<List<object>>();
            if (_walkDepth == pool.Count) pool.Add(new List<object>(64));
            var st = pool[_walkDepth++];
            st.Add(n);
            try
            {
                while (st.Count > 0)
                {
                    var x = st[st.Count - 1];
                    st.RemoveAt(st.Count - 1);
                    f(x);
                    int m = st.Count;
                    Children(x, st);
                    if (st.Count - m > 1) st.Reverse(m, st.Count - m); // the first child on top
                }
            }
            finally { st.Clear(); _walkDepth--; }
        }

        /// <summary>
        /// Throws when the tree below a statement is deeper than max (SlimScript.MaxExpressionDepth): the binder and the
        /// emitter recurse on it, and a stack overflow ends the process (IL2CPP cannot catch it).
        /// </summary>
        static void CheckDepth(List<Stmt> stmts, int max)
        {
            var st = new List<object>();
            var depth = new List<int>();
            foreach (var s in stmts) { st.Add(s); depth.Add(1); }
            while (st.Count > 0)
            {
                var x = st[st.Count - 1]; int d = depth[depth.Count - 1];
                st.RemoveAt(st.Count - 1); depth.RemoveAt(depth.Count - 1);
                if (d > max)
                    throw new SlimCsException($"式が深すぎます (上限 {max}: SlimScript.MaxExpressionDepth)", x is Expr e ? e.Pos : ((Stmt)x).Pos);
                int m = st.Count;
                Children(x, st);
                for (int i = m; i < st.Count; i++) depth.Add(d + 1);
            }
        }

        /// <summary>
        /// The backstop for MaxExpressionDepth (a deep tree the limit lets through on a small stack, or a compile that starts
        /// deep in the host's stack): a SlimCsException instead of a stack overflow. Compile time only.
        /// </summary>
        /// <summary>
        /// A readonly field of a host type cannot be assigned (`date._dateData = 0` would break DateTime), nor a field of a
        /// struct held in one: the target's member chain is followed while the outer value is a struct.
        /// </summary>
        static void Writable(Expr target, int pos)
        {
            for (var e = target; e is MemberExpr m && m.M != null; e = m.Target)
            {
                if ((m.M.Kind == MemberKind.Field || m.M.Kind == MemberKind.StructField) && m.M.Field is System.Reflection.FieldInfo f && f.IsInitOnly)
                    throw new SlimCsException($"readonly フィールド '{f.DeclaringType?.Name}.{f.Name}' には代入できません", pos);
                if (m.Target == null || m.Target.Type == null || !m.Target.Type.IsValueType) break;
            }
        }

        /// <summary>Where the stack was when the compile started (0: not compiling on this thread).</summary>
        [ThreadStatic] static long StackTop;

        /// <summary>
        /// The stack a compile may take (the parser, binder and emitter recurse on deep code): compile on a thread with at
        /// least twice this. IL2CPP's TryEnsureSufficientExecutionStack always says yes (libil2cpp:
        /// RuntimeHelpers::SufficientExecutionStack returns true), so this budget is what stops a deep expression there.
        /// (256 KB was too little: 54 nested parentheses take it on a Debug CoreCLR, whose frames are the largest)
        /// </summary>
        internal const int StackBudget = 512 * 1024;

        // Below this much stack used since the compile started, the runtime is not asked (TryEnsureSufficientExecutionStack is a
        // native call: on Mono, the Editor's, the parser and binder spent a few % of a compile in it, once per node)
        const int StackAsk = 64 * 1024;

        internal static unsafe void EnoughStack(int pos)
        {
#if !SLIMCS
            byte here;
            long top = StackTop, used = top - (long)&here;
            if (top != 0 && used < StackAsk) return;
            if (top != 0 && used > StackBudget || !System.Runtime.CompilerServices.RuntimeHelpers.TryEnsureSufficientExecutionStack())
#else
            if (!System.Runtime.CompilerServices.RuntimeHelpers.TryEnsureSufficientExecutionStack())
#endif
                throw new SlimCsException("式が深すぎます (スタックが足りません。式を分けるか、SlimScript.MaxExpressionDepth を下げます)", pos);
        }

        static void ResetBinding(object n)
        {
            switch (n)
            {
                case NameExpr x: x.Local = null; x.M = null; x.Via = null; break;
                case MemberExpr x: x.M = null; break;
                case UnaryExpr x: x.OpMethod = null; x.Compound = null; break;
                case BinaryExpr x: x.Lowered = null; x.OpMethod = null; x.OpType = null!; x.Lifted = null; x.ScriptOp = null; break;
                case AssignExpr x: x.Compound = null; x.ScriptSet = null; break;
                case NewExpr x: x.Ctor = null; x.Factory = null; x.ScriptCtor = null; break;
                case IndexExpr x: x.Indexer = null; x.ScriptGet = null; x.CachedArr = x.CachedIdx = -1; break;
                case LambdaExpr x: x.DelegateType = null; break;
                case TupleExpr x: x.New = null; x.Target = null; break;
                case SpanArgExpr x: x._call = null; break;
                case SwitchExpr x: x.ArmLocals = null; x.ArmCasts = null; break;
                case SpanExpr x: x._copy = null; break;
                case IsExpr x: x.Decl = null; break;
                case CallExpr x:
                    if (x.OrigArgs != null) { x.Args.Clear(); x.Args.AddRange(x.OrigArgs); x.Callee = x.OrigCallee!; x.HasThis = x.OrigHasThis; }
                    x.Func = null; x.Before = x.After = null; x.Branches = null; x.Known = null; x.Fallback = null; x.Recv = null; x.Method = null; x.Receiver = null;
                    break;
                case RefArgExpr x: if (x.DeclName != null) x.Operand = null; x.Finalized = false; break;
                case FuncDeclStmt x: x.Info = null; break;
            }
            if (n is Expr e && !(e is LitExpr) && !(e is HoleExpr)) { e.Type = null; if (e is CastExpr ce) ce.Enum = null; else ExprEnums?.Remove(e); } // literals and holes are typed where they are made (Enum: set by Bind, but a literal's `E.A` by the parser)
        }

        static unsafe ScriptProgram Compile3(SlimScript? engine, SourceMap map, int sourceEnd, Parser.Prepared pre, List<string> used, string[] paramNames, Type[] paramTypes, Type? result, bool isVoid, Dictionary<int, Type[]> hints)
        {
            bool outer = StackTop == 0;
#if !SLIMCS
            byte here;
            if (outer) StackTop = (long)&here; // (a compile inside a compile measures from the outer one)
#endif
            var savedExp = ExpandedAt; ExpandedAt = null; // (this compile's LINQ loops: CompilerClosures)
            try { return Compile3Body(engine, map, sourceEnd, pre, used, paramNames, paramTypes, result, isVoid, hints); }
            finally { if (outer) { StackTop = 0; ExprEnums?.Clear(); } ExpandedAt = savedExp; }
        }

        static ScriptProgram Compile3Body(SlimScript? engine, SourceMap map, int sourceEnd, Parser.Prepared pre, List<string> used, string[] paramNames, Type[] paramTypes, Type? result, bool isVoid, Dictionary<int, Type[]> hints)
        {
            int nesting = engine?.MaxNesting ?? 64;
            var stmts = Parser.Parse(pre, nesting);
            CheckDepth(stmts, engine?.MaxExpressionDepth ?? SlimScript.DefaultMaxExpressionDepth);
            Compiler? c = null;
            if (!TwoPass)
            {
                // one pass: the slots are numbered per region and laid out at the end (Relocate); a region too big, or
                // results of different types (an inferred result: InferredResult): two passes
                Predicted = PredictLinq(stmts);
                try
                {
                    try { c = Compile(engine, used, stmts, sourceEnd, paramNames, paramTypes, result, isVoid, hints, null, pre.Tokens.Count, true); }
                    finally { Predicted = null; }
                    // a LINQ loop guessed wrong (CompilerClosures.Predicted): again, knowing (as pass 2 does). Else variables only
                    // its lambdas used stay captured (an EnvClose per iteration), or a delegate's are not
                    if (c.StaleCaptures())
                        c = Compile(engine, used, Parser.Parse(pre, nesting), sourceEnd, paramNames, paramTypes, result, isVoid, hints, null, pre.Tokens.Count, true);
                }
                catch (TagOverflow) { }
                if (c != null && c._inferTop)
                {
                    var d = DecideResult(c._resTypes);
                    if (d != null) foreach (var t in c._resTypes) if (t != TNull && t != d) { c = null; break; }
                    if (c != null) c._result = d;
                }
                if (c != null && !c.Relocate()) c = null;
                if (c == null) stmts = Parser.Parse(pre, nesting);
            }
            return Program(c ?? CompileTwoPass(engine, used, stmts, sourceEnd, pre, paramNames, paramTypes, result, isVoid, hints, nesting), engine, map, paramNames, paramTypes, isVoid);
        }

        /// <summary>SLIMCS_TWOPASS=1: every compile takes the two passes (as a script without a declared result type does).</summary>
        static readonly bool TwoPass = Environment.GetEnvironmentVariable("SLIMCS_TWOPASS") == "1";

        static Compiler CompileTwoPass(SlimScript? engine, List<string> used, List<Stmt> stmts, int sourceEnd, Parser.Prepared pre, string[] paramNames, Type[] paramTypes, Type? result, bool isVoid, Dictionary<int, Type[]> hints, int nesting)
        {
            // pass 1 discovers the constants, pass 2 emits with the constant slots reserved
            var c1 = Compile(engine, used, stmts, sourceEnd, paramNames, paramTypes, result, isVoid, hints, null, pre.Tokens.Count);
            c1._decided = c1._inferTop ? DecideResult(c1._resTypes) : null;
            // pass 2 binds the same tree again: pass 1's rewrites undone, its annotations cleared (one parse instead of two)
            if (c1._undo != null) { for (int u = c1._undo.Count - 1; u >= 0; u--) Apply(c1._undo[u]); c1._undo.Clear(); _spareUndo = c1._undo; }
            foreach (var st in stmts) Walk(st, ResetBinding);
            // pass 2 lays out the constants first, which shifts every value slot by 8 * consts
            // (the lambdas' regions follow the top level's, which grows by its captured region: CompilerClosures)
            var c = Compile(engine, used, stmts, sourceEnd, paramNames, paramTypes, result, isVoid, hints, c1, 0);
            if (VerifyReuse)
            {
                // SLIMCS_VERIFY_REUSE=1: pass 2 on a freshly parsed tree must give the same program (after a change to the binder)
                var cf = Compile(engine, used, Parser.Parse(pre, nesting), sourceEnd, paramNames, paramTypes, result, isVoid, hints, c1, 0);
                int k = 0, n = Math.Min(c._code.Count, cf._code.Count);
                while (k < n && c._code[k] == cf._code[k]) k++;
                if (k != c._code.Count || k != cf._code.Count || c._pool.Count != cf._pool.Count || c._maxVal != cf._maxVal || c._maxRef != cf._maxRef)
                    throw new InvalidOperationException($"pass 2 on the reused tree differs from a fresh parse: code at {k} of {c._code.Count} / {cf._code.Count}, pool {c._pool.Count} / {cf._pool.Count}");
            }
            return c;
        }

        /// <summary>The list's own array (Count items of it are the list): the program copies the code to native memory anyway.</summary>
#if !SLIMCS
        static int IntItemsAt = -2; // (measured on first use: a static initializer here ran before CompilerList's ListLayouts was made)
        static int[] Items(List<int> l) => (IntItemsAt == -2 ? IntItemsAt = ListLayout(typeof(List<int>)).Items : IntItemsAt) >= 0 ? System.Runtime.CompilerServices.Unsafe.As<byte, int[]>(ref System.Runtime.CompilerServices.Unsafe.Add(ref Boxes.Payload(l), IntItemsAt)) : l.ToArray();
#else
        static int[] Items(List<int> l) => l.ToArray();
#endif

        static ScriptProgram Program(Compiler c, SlimScript? engine, SourceMap map, string[] paramNames, Type[] paramTypes, bool isVoid)
        {
            var consts = c._consts;
            var constInit = new long[c._resBytes / 8 + consts.Count];
            foreach (var kv in consts) constInit[c.Moved(kv.Value) / 8] = kv.Key;
            var resType = isVoid ? typeof(void) : c._result ?? typeof(void);
            // Throw / CallFin / ... exist only in Vm.ExecEh: any program that uses them runs there (even with an empty table)
            EhEntry[]? eh = c._eh.Count == 0 && !c._ehOps ? null : c._eh.ToArray();
            if (eh != null)
            {
                // calls stay in the loop: an exception is matched against the function running at the throw, then its callers
                // (VmHelpers.HandleEh walks the frame's call records); lambdas invoked from the host run on ExecEh too
                foreach (var o in c._pool) if (o is LambdaInfo li) li.Eh = eh;
            }
            GlobalSlot[]? globals = null;
            if (c._globals.Count > 0)
            {
                globals = new GlobalSlot[c._globals.Count];
                int gi = 0;
                foreach (var l in c._globals.Values)
                    globals[gi++] = new GlobalSlot { G = l.Global!, Slot = c.Moved(l.Slot), Kind = IsRef(l.Type) ? 0 : IsStruct(l.Type) && SlimBindings.SizeOf(l.Type) > 8 ? SlimBindings.SizeOf(l.Type) : -1 };
            }
            // the script's top-level variables and functions, read by name after a run (ScriptProgram.Evaluate(name))
            var names = new Dictionary<string, (Type, int)>();
            foreach (var l in c._locals.Values)
                if (l.LamDepth == 0 && !l.Alias && l.Global == null && l.Pending == null && l.Name.Length > 0 && l.Name[0] != '$' && l.Name.IndexOf('`') < 0 && l.Name.IndexOf('.') < 0 && Array.IndexOf(paramNames, l.Name) < 0)
                    names[l.Name] = (l.Type, c.Moved(l.Slot));
            return new ScriptProgram(Items(c._code), c._code.Count, c._pool.ToArray(), c._maxVal, c._maxRef, resType, c._paramSlots, constInit) { Names = names, Types = c._classList.ToArray(), FreshFrames = c._captures && (c._anonLambda || c._fnValue), PosMap = c._posMap.ToArray(), Eh = eh, Loops = c._enumLoops.Count == 0 ? null : c._enumLoops.ToArray(), LamRanges = c._enumLoops.Count == 0 || c._lamRanges.Count == 0 ? null : c._lamRanges.ToArray(), Globals = globals, Map = map, Engine = engine, Raw = engine == null, MaxSteps = engine?.MaxSteps ?? 0, Nul = NullableMask(paramTypes, resType), Prep = globals != null || (engine?.MaxSteps ?? 0) > 0 };
        }

        /// <summary>Which parameters (bit i) and the result (bit 31) are Nullable&lt;T&gt;: they live in ref slots.</summary>
        internal static int NullableMask(Type[] ts, Type? r)
        {
            int m = 0;
            for (int i = 0; i < ts.Length && i < 31; i++) if (Nullable.GetUnderlyingType(ts[i]) != null) m |= 1 << i;
            if (r != null && Nullable.GetUnderlyingType(r) != null) m |= 1 << 31;
            return m;
        }

        // the host's values this script uses (by name). They sit below the locals and are filled when a run starts
        readonly Dictionary<string, Local> _globals = new Dictionary<string, Local>();
        SlimScript? _engine;

        int[] _paramSlots = Array.Empty<int>();

        Type? _decided; // pass 1: the result type it decided (an inferred result)

        /// <summary>A pass: the first (c1 null) finds the constants and sizes, the second (c1: the first) emits with them.</summary>
        static Compiler Compile(SlimScript? engine, List<string> usedGlobals, List<Stmt> stmts, int sourceEnd, string[] paramNames, Type[] paramTypes, Type? result, bool isVoid, Dictionary<int, Type[]> hints, Compiler? c1, int tokens, bool tags = false)
        {
            bool saved = OnePass; OnePass = tags; // (a compile inside a compile has its own)
            try { return CompilePass(engine, usedGlobals, stmts, sourceEnd, paramNames, paramTypes, result, isVoid, hints, c1, tokens, tags); }
            finally { OnePass = saved; }
        }

        static Compiler CompilePass(SlimScript? engine, List<string> usedGlobals, List<Stmt> stmts, int sourceEnd, string[] paramNames, Type[] paramTypes, Type? result, bool isVoid, Dictionary<int, Type[]> hints, Compiler? c1, int tokens, bool tags = false)
        {
            var consts = c1?._consts;
            int lamVal = c1 == null ? -1 : c1._outerMaxVal + 8 * c1._consts.Count + c1._topCap.Val, lamRef = c1 == null ? -1 : c1._outerMaxRef + c1._topCap.Ref;
            var lamSizes = c1?._lamSizes; var decided = c1?._decided; var capSizes = c1?._capSizes;
            (int, int)? topCap = c1 == null ? null : c1._topCap;
            var c = new Compiler(result, isVoid, consts, tags);
            // pass 1 / one pass: estimated from the token count (Stb: 2.0 code ints, 0.46 position ints a token); pass 2: the
            // sizes pass 1 reached (the lists would grow by doubling)
            int codeSize = c1 != null ? c1._code.Count + 64 : tokens * 2, posSize = c1 != null ? c1._posMap.Count + 64 : tokens / 2;
            if (codeSize > c._code.Capacity) c._code.Capacity = codeSize;
            if (posSize > c._posMap.Capacity) c._posMap.Capacity = posSize;
            c._engine = engine;
            c._hints = hints;
            c._inferTop = result == null && !isVoid;
            if (c._inferTop)
            {
                if (c._final) c._result = decided;
                MarkResults(stmts);
            }
            if (engine != null)
            {
                c._usings.Clear();
                c._usings.AddRange(engine.Namespaces);
                foreach (var name in usedGlobals)
                {
                    var g = engine.Globals[name];
                    if (!IsSupported(g.Type)) continue; // using it reports "not found"
                    var l = c.Declare(name, g.Type, 0);
                    l.Global = g;
                    c._locals.Remove(name); c._scopeNames.Remove(name);
                    c._globals.Add(name, l);
                }
            }
            c._lamVal = lamVal; c._lamRef = lamRef;
            if (lamSizes != null) c._lamSizesIn = lamSizes;
            c._capSizesIn = capSizes;
            // types the host passes in are nameable without a `using`
            foreach (var t in paramTypes) if (t.Namespace != null) { c._ownUsings.Add(t.Namespace); if (!c._usings.Contains(t.Namespace)) c._usings.Add(t.Namespace); }
            if (result?.Namespace != null) { c._ownUsings.Add(result.Namespace); if (!c._usings.Contains(result.Namespace)) c._usings.Add(result.Namespace); }
            c.TypeNamesChanged();
            var paramSlots = new int[paramNames.Length];
            for (int i = 0; i < paramNames.Length; i++)
            {
                if (!IsSupported(paramTypes[i])) throw new SlimCsException($"引数の型 {paramTypes[i]} は使えません", 0);
                paramSlots[i] = c.Declare(paramNames[i], paramTypes[i], 0).Slot;
            }
            if (result != null && !IsSupported(result)) throw new SlimCsException($"結果の型 {result} は使えません", 0);
            if (result == null && !isVoid)
            {
                // Run(): paths that never produce a value read zeros / null
                c.Emit(Op.Const, 0, 0, 0);
                c.Emit(Op.ConstRef, 0, c.PoolIndex(null));
            }
            c.HoistFunctions(stmts);
            foreach (var s in stmts) if (!(s is FuncDeclStmt || s is ClassDeclStmt)) c._inPlace.UnionWith(InPlaceNames(s, c._mutating)); // the script's own statements (functions are analyzed on their own: CompilerStructs)
            {
                // box recycling for the script's own variables: not those a function / lambda uses (they may share a box there)
                var top = new BlockStmt();
                var captured = new HashSet<string>();
                foreach (var s in stmts)
                    if (s is FuncDeclStmt) Names(s, captured); // (a class's methods do not see the script's variables)
                    else if (s is ClassDeclStmt) { }
                    else { top.Body.Add(s); captured.UnionWith(Info(s).Captured); }
                c._noRecycle = false;
                c._recycleParams = new HashSet<Local>();
                c._recycleSlots = c.RecycleSlots(Info(top), captured, paramNames);
                c._capturedNames = captured;
                c._topEscaping = c.Escaping(top); // (the names the script's own lambdas use: a function's names are its own)
                if (topCap is (int, int) need) c.ReserveCap(need); // pass 2: the top level's captured region (CompilerClosures)
                else if (tags) c.TagCap(RTopCap);
            }
            // the script's value is its last statement; function declarations may follow it
            int lastIndex = stmts.Count - 1;
            while (lastIndex >= 0 && (stmts[lastIndex] is FuncDeclStmt || stmts[lastIndex] is ClassDeclStmt)) lastIndex--;
            for (int i = 0; i < stmts.Count; i++)
            {
                if (!c._inferTop && i == lastIndex && !isVoid && stmts[i] is ExprStmt last)
                {
                    c.ReturnValue(last.E);
                    c.EndStatement();
                    if (lastIndex < stmts.Count - 1) c.EmitJump(Op.Jmp, c._end); // the result is set: skip to the end
                }
                else c.Statement(stmts[i]);
            }
            if (result != null && !(lastIndex >= 0 && (stmts[lastIndex] is ExprStmt || stmts[lastIndex] is ReturnStmt)))
                throw new SlimCsException("スクリプトは return か式で終わらなければなりません", sourceEnd);
            c.Mark(c._end);
            c.Emit(Op.Ret);
            c.ApplyFixups();
            c._paramSlots = paramSlots;
            return c;
        }

        static long Bits(object v) => v switch
        {
            int i => i,
            long l => l,
            sbyte sb => sb,
            byte by => by,
            short sh => sh,
            ushort us => us,
            uint ui => ui,
            ulong ul => (long)ul,
            bool b => b ? 1 : 0,
            char ch => ch,
            float f => BitConverter.SingleToInt32Bits(f) & 0xFFFFFFFFL,
            double d => BitConverter.DoubleToInt64Bits(d),
            _ => throw new InvalidOperationException(),
        };

        int ConstSlot(object v)
        {
            long bits = Bits(v);
            if (_consts.TryGetValue(bits, out int slot)) return slot;
            if (_final) throw new InvalidOperationException("constant set changed between passes");
            slot = (_tags ? TagV(RConst) : _resBytes) + 8 * _consts.Count;
            _consts.Add(bits, slot);
            return slot;
        }

        // ---- types ----

        /// <summary>Types a script value can have: the numeric types, bool, char, enums, unmanaged structs, reference types.</summary>
        // IsSupported / IsBoxed / IsNullable of a runtime type, per thread: they read IsValueType, IsEnum, IsByRefLike,
        // Nullable.GetUnderlyingType, ... (calls into the runtime on IL2CPP) and the binder asks for every node.
        // Script types (made per compile) are not kept.
        // Script types (made per compile) keep theirs in a field (ScriptClassType.Flags, ..): a TypeDelegator answers each of
        // these through its runtime type, and the self-compile asks about its classes millions of times.
        // Bits 8 and up: KindOf (without a script value struct's own kind, which KindOf checks first).
        const int FKnown = 1, FSupported = 2, FBoxed = 4, FNullable = 8, FRefLike = 16, FPointer = 32, KindShift = 8;
        [ThreadStatic] static Dictionary<Type, int>? _typeFlags;
        static readonly Type RuntimeTypeType = typeof(int).GetType();

        static int Flags(Type t)
        {
            if (t.GetType() != RuntimeTypeType)
            {
                switch (t)
                {
                    case ScriptClassType c: return c.Flags != 0 ? c.Flags : c.Flags = FlagsCore(t);
                    case ScriptGenericType g: return g.Flags != 0 ? g.Flags : g.Flags = FlagsCore(t);
                    case ScriptArrayType a: return a.Flags != 0 ? a.Flags : a.Flags = FlagsCore(t);
                    case ScriptEnumType e: return e.Flags != 0 ? e.Flags : e.Flags = FlagsCore(t);
                    default: return 0;
                }
            }
            var map = _typeFlags ??= new Dictionary<Type, int>();
            if (map.TryGetValue(t, out int f)) return f;
            f = FlagsCore(t);
            map[t] = f;
            return f;
        }

        static int FlagsCore(Type t)
        {
            bool boxed = BoxedCore(t);
            return FKnown | (SupportedCore(t) ? FSupported : 0) | (boxed ? FBoxed : 0) | (t.IsValueType && Nullable.GetUnderlyingType(t) != null ? FNullable : 0)
                | (PtrInvokers.RefLike(t) ? FRefLike : 0) | (t.IsPointer ? FPointer : 0) | (int)KindCore(t, boxed) << KindShift;
        }

        /// <summary>PtrInvokers.RefLike, cached.</summary>
        static bool RefLike(Type t) { int f = Flags(t); return f != 0 ? (f & FRefLike) != 0 : PtrInvokers.RefLike(t); }

        /// <summary>A pointer or a ref struct (a field / slot the compiler does not touch in place).</summary>
        static bool PtrOrRefLike(Type t) { int f = Flags(t); return f != 0 ? (f & (FRefLike | FPointer)) != 0 : t.IsPointer || PtrInvokers.RefLike(t); }

        internal static bool IsSupported(Type t) { int f = Flags(t); return f != 0 ? (f & FSupported) != 0 : SupportedCore(t); }

        static bool SupportedCore(Type t)
        {
            if (Num(t) > 0 || t == TBool) return true;
            if (t.IsByRef || t.IsPointer || t == typeof(void) || t.ContainsGenericParameters) return false;
            if (t.IsEnum) return true;
            if (t.IsValueType) return !PtrInvokers.RefLike(t);
            return true;
        }

        /// <summary>
        /// Value types kept as a box in a reference slot: structs that hold references (KeyValuePair&lt;string, int&gt;) and
        /// Nullable&lt;T&gt; (null, or a boxed T). A box is never changed while another variable may share it: an instruction that
        /// writes into one (a field assignment, a method that is not readonly) copies the box into its variable first.
        /// </summary>
        internal static bool IsBoxed(Type t) { int f = Flags(t); return f != 0 ? (f & FBoxed) != 0 : BoxedCore(t); }

        static bool BoxedCore(Type t) =>
            t.IsValueType && !t.IsPrimitive && !t.IsEnum && !PtrInvokers.RefLike(t) && t != TNull && (Nullable.GetUnderlyingType(t) != null || !IsUnmanagedStruct(t));

        static bool IsNullable(Type t) { int f = Flags(t); return f != 0 ? (f & FNullable) != 0 : t.IsValueType && Nullable.GetUnderlyingType(t) != null; }

        /// <summary>A boxed struct whose fields can be written (not a Nullable&lt;T&gt;).</summary>
        static bool IsBoxedStruct(Type t) => IsBoxed(t) && !IsNullable(t);

        static Kind KindOf(Type t)
        {
            if (t is ScriptClassType { Class: { Value: { IsPrimitive: true } pv } }) return KindOf(pv); // a value struct of 1 to 8 bytes: an int / long
            if (t == TInt || t == TBool) return Kind.I32;
            if (t == TFloat) return Kind.F32;
            if (t == TDouble) return Kind.F64;
            // small and unsigned integers share the int / long slots (the VM has no kinds for them):
            // byte / ushort / char are kept zero-extended; of sbyte / short only the low bits are defined (sign-extended when widened)
            int n = Num(t);
            if (n > 0) return n >= 8 ? Kind.I64 : Kind.I32;
            int f = Flags(t);
            return f != 0 ? (Kind)(f >> KindShift) : KindCore(t, IsBoxed(t));
        }

        static Kind KindCore(Type t, bool boxed)
        {
            int n = Num(t);
            if (n > 0) return n >= 8 ? Kind.I64 : Kind.I32;
            if (t == TBool) return Kind.I32;
            if (t.IsEnum) return Num(Enum.GetUnderlyingType(t)) >= 8 ? Kind.I64 : Kind.I32;
            if (t.IsValueType && !t.IsPrimitive && t != TNull) return boxed ? Kind.Ref : Kind.Struct;
            return Kind.Ref;
        }

        internal static bool IsRef(Type t) => KindOf(t) == Kind.Ref;

        /// <summary>Numeric type index: 1 sbyte, 2 byte, 3 short, 4 ushort, 5 char, 6 int, 7 uint, 8 long, 9 ulong, 10 float, 11 double; 0 otherwise.</summary>
        static int Num(Type t) =>
            t == TInt ? 6 : t == TDouble ? 11 : t == TFloat ? 10 : t == TLong ? 8 : t == TChar ? 5 : t == TByte ? 2
            : t == TUInt ? 7 : t == TULong ? 9 : t == TShort ? 3 : t == TUShort ? 4 : t == TSByte ? 1 : 0;

        static readonly Type[] NumTypes = { null!, TSByte, TByte, TShort, TUShort, TChar, TInt, TUInt, TLong, TULong, TFloat, TDouble };

        // implicit numeric conversions (C# 10.2.3): bit n of ImplicitTo[from] is set when from converts to n
        static readonly int[] ImplicitTo =
        {
            0,
            1 << 3 | 1 << 6 | 1 << 8 | 1 << 10 | 1 << 11,                                       // sbyte
            1 << 3 | 1 << 4 | 1 << 6 | 1 << 7 | 1 << 8 | 1 << 9 | 1 << 10 | 1 << 11,            // byte
            1 << 6 | 1 << 8 | 1 << 10 | 1 << 11,                                                // short
            1 << 6 | 1 << 7 | 1 << 8 | 1 << 9 | 1 << 10 | 1 << 11,                              // ushort
            1 << 4 | 1 << 6 | 1 << 7 | 1 << 8 | 1 << 9 | 1 << 10 | 1 << 11,                     // char
            1 << 8 | 1 << 10 | 1 << 11,                                                         // int
            1 << 8 | 1 << 9 | 1 << 10 | 1 << 11,                                                // uint
            1 << 10 | 1 << 11,                                                                  // long
            1 << 10 | 1 << 11,                                                                  // ulong
            1 << 11,                                                                            // float
            0,
        };

        static bool IsNumeric(Type t) => Num(t) > 0;
        static bool IsIntegral(Type t) { int n = Num(t); return n > 0 && n < 10; }
        static Type Under(Type t) => t.IsEnum ? Enum.GetUnderlyingType(t) : t;

        /// <summary>Unary numeric promotion: types smaller than int become int.</summary>
        static Type UProm(Type t) => Num(t) < 6 ? TInt : t;

        /// <summary>Binary numeric promotion (C# 12.4.7.3); null when the operands do not mix (ulong with a signed type).</summary>
        static Type? Promote(Type a, Type b)
        {
            int x = Num(a), y = Num(b);
            if (x == 11 || y == 11) return TDouble;
            if (x == 10 || y == 10) return TFloat;
            if (x == 9 || y == 9) { int o = x == 9 ? y : x; return o == 1 || o == 3 || o == 6 || o == 8 ? null : TULong; }
            if (x == 8 || y == 8) return TLong;
            if (x == 7 || y == 7) { int o = x == 7 ? y : x; return o == 1 || o == 3 || o == 6 ? TLong : TUInt; }
            return TInt;
        }

        /// <summary>Promotion for the operands of b: an int constant takes the unsigned type of the other side when it fits.</summary>
        static Type? Promote(BinaryExpr b, Type l, Type r)
        {
            if ((r == TUInt || r == TULong) && ConstFits(b.Left, r)) return r;
            if ((l == TUInt || l == TULong) && ConstFits(b.Right, l)) return l;
            return Promote(l, r);
        }

        /// <summary>An integer constant converts implicitly to a narrower / unsigned integer type when its value fits.</summary>
        static bool ConstFits(Expr e, Type to)
        {
            long v;
            if (e is LitExpr { Value: int i }) v = i;
            else if (e is MemberExpr { M: { Kind: MemberKind.Const, ConstValue: int mi } }) v = mi; // int.MaxValue
            else if (e is MemberExpr { M: { Kind: MemberKind.Const, ConstValue: long ml } } && to == TULong) v = ml; // long.MaxValue
            else if (e is LitExpr { Value: long l } && to == TULong) v = l;
            else return false;
            switch (Num(to))
            {
                case 1: return v >= sbyte.MinValue && v <= sbyte.MaxValue;
                case 2: return v >= 0 && v <= byte.MaxValue;
                case 3: return v >= short.MinValue && v <= short.MaxValue;
                case 4: return v >= 0 && v <= ushort.MaxValue;
                case 7: return v >= 0 && v <= uint.MaxValue;
                case 9: return v >= 0;
            }
            return false;
        }

        static bool ImplicitlyConvertible(Type from, Type to) => StdImplicit(from, to) || UserConversion(from, to, false) != null;

        /// <summary>Converts a boxed script result to the type Evaluate&lt;T&gt; asks for (implicit conversions only).</summary>
        internal static bool ConvertResult(object o, Type to, out object? r)
        {
            r = null;
            var from = o.GetType();
            to = Nullable.GetUnderlyingType(to) ?? to;
            if (to.IsInstanceOfType(o)) { r = o; return true; }
            if (Num(from) > 0 && Num(to) > 0 && (ImplicitTo[Num(from)] >> Num(to) & 1) != 0)
            {
                r = Convert.ChangeType(o, to, System.Globalization.CultureInfo.InvariantCulture);
                return true;
            }
            var m = UserConversion(from, to, false);
            if (m == null) return false;
            var pt = Params(m)[0].ParameterType;
            if (pt != from && !ConvertResult(o, pt, out o!)) return false;
            r = m.Invoke(null, new[] { o });
            return true;
        }

        static readonly Dictionary<(Type, Type, bool), System.Reflection.MethodInfo?> Conversions = new Dictionary<(Type, Type, bool), System.Reflection.MethodInfo?>();

        /// <summary>
        /// A user-defined conversion operator from `from` to `to` declared by either type: op_Implicit, and op_Explicit too for casts.
        /// Its parameter is `from` itself or a type `from` converts to by a standard conversion (int -> decimal's op_Implicit(int)).
        /// </summary>
        static System.Reflection.MethodInfo? UserConversion(Type from, Type to, bool explicitToo)
        {
            if (from == to || from == TNull || from == TVoid || to == TVoid || IsMarker(from) || IsMarker(to)) return null;
            bool Plain(Type t) => t.IsPrimitive && t != typeof(IntPtr) && t != typeof(UIntPtr) || t.IsEnum || t == TString || t == typeof(object) || t.IsArray || t.IsInterface;
            if (Plain(from) && Plain(to)) return null;
            lock (Conversions)
            {
                if (Conversions.TryGetValue((from, to, explicitToo), out var found)) return found;
                int best = 0;
                foreach (var owner in new[] { from, to })
                {
                    if (Plain(owner)) continue;
                    foreach (var m in owner.GetMethods(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static))
                    {
                        if (m.Name != "op_Implicit" && !(explicitToo && m.Name == "op_Explicit")) continue;
                        if (m.ReturnType != to) continue;
                        var p = Params(m)[0].ParameterType;
                        int score = p == from ? 4 : StdImplicit(from, p) ? 2 : 0;
                        if (score == 0) continue;
                        if (m.Name == "op_Implicit") score++;
                        if (score > best) { best = score; found = m; }
                    }
                }
                if (!ScriptTypes.IsScript(from) && !ScriptTypes.IsScript(to)) Conversions[(from, to, explicitToo)] = found; // (a script type keeps its program)
                return found;
            }
        }

        /// <summary>Standard implicit conversions (identity, numeric, reference upcast, boxing).</summary>
        static bool StdImplicit(Type from, Type to)
        {
            if (from == to) return true;
            if (to == typeof(ReadOnlyMemory<char>) && (from == TString || from == typeof(char[]))) return true; // a ReadOnlySpan<char> of a string / char array (IntoAs)
            if (from is ScriptGenericType { Tagged: true } || to is ScriptGenericType { Tagged: true }) return StdImplicit(ScriptGenericType.Untagged(from), ScriptGenericType.Untagged(to)); // names (a tuple's, a delegate type's): an identity conversion
            if (to is ScriptClassType && from == typeof(ScriptObject)) return true; // a delegate's erased result / parameter (not checked)
            if (to is ScriptClassType { Class: { Value: { } tv } } && ReferenceEquals(from, tv) || from is ScriptClassType { Class: { Value: { } fv } } && ReferenceEquals(to, fv)) return true; // a value struct <-> its BitsN (erased signatures)
            if (from == TNull && to is ScriptClassType { Class: { Value: { } } }) return true; // `default` (StructValue makes it the zero value)
            if (from == TNull) return IsRef(to) && !IsBoxedStruct(to);
            if (IsNullable(to) && !IsNullable(from)) return StdImplicit(from, Nullable.GetUnderlyingType(to)!); // T -> T?
            int nf = Num(from);
            if (nf > 0) { int nt = Num(to); if (nt > 0) return (ImplicitTo[nf] >> nt & 1) != 0; }
            if (from is ScriptClassType rsc && !(to is ScriptClassType) && to != typeof(object) && rsc.Class.RelayFor(to) != null) return true; // its relay (EmitConvert)
            if (from is ScriptClassType fsc && to.IsInterface && !(to is ScriptClassType) && fsc.Class.ImplementsHost(ScriptTypes.Erase(to))) return true; // wrapped (EmitConvert)
            if (IsRef(from) && IsRef(to) && !IsMarker(from)) return to.IsAssignableFrom(from); // reference upcast
            if (IsBoxing(from, to)) return true;
            return false;
        }

        /// <summary>Value type to object / an interface it implements / ValueType / Enum.</summary>
        static bool IsBoxing(Type from, Type to) => !IsRef(from) && IsRef(to) && from != TVoid && to.IsAssignableFrom(from);

        static bool ExplicitlyConvertible(Type from, Type to) =>
            ImplicitlyConvertible(from, to) || (IsNumeric(from) && IsNumeric(to))
            || (from.IsEnum && IsIntegral(to)) || (IsIntegral(from) && to.IsEnum) || (from.IsEnum && to.IsEnum)
            || (IsRef(from) && from != TNull && !IsMarker(from) && (IsRef(to)
                ? from.IsAssignableFrom(to) || from.IsInterface || to.IsInterface // downcast / interface cast (checked at run time)
                : to != TVoid && from.IsAssignableFrom(to)))
            || UserConversion(from, to, true) != null;                    // unbox

        static string Name(Type t) => t == TNull ? "null" : t.Name;

        // ---- emit helpers ----

        void Emit(int op) => _code.Add(op);
        void Emit(int op, int a) { _code.Add(ExtOp(op)); _code.Add(a); }
        readonly List<int> _jmps = new List<int>(); // positions of the plain Jmps (lambda bodies thread the ones to their RetF)
        int _lastMov = -1; // position of the last Mov (Mov; Mov => Mov2 peephole)

        void Emit(int op, int a, int b)
        {
            if (op == Op.Mov || op == Op.Mov4 || op == Op.Mov12)
            {
                if (_lastMov >= 0 && _lastMov == _code.Count - 3 && _barrier <= _lastMov && _code[_lastMov] == op)
                {
                    _code[_lastMov] = Mov2Of(op);
                    _code.Add(a); _code.Add(b);
                    _lastMov = -1;
                    return;
                }
                _lastMov = _code.Count;
            }
            _code.Add(ExtOp(op)); _code.Add(a); _code.Add(b);
        }
        static int Mov2Of(int op) => op == Op.Mov ? Op.Mov2 : op == Op.Mov4 ? Op.Mov4x2 : op == Op.Mov12 ? Op.Mov12x2 : -1;

        void Emit(int op, int a, int b, int c)
        {
            if ((op == Op.AddI32 || op == Op.AddI32Imm || op == Op.AddI64) && a == b) _lastAdd = _code.Count; // v += step: may fuse with the jump that follows
            _code.Add(ExtOp(op)); _code.Add(a); _code.Add(b); _code.Add(c);
        }

        void Emit(int op, int a, int b, int c, int d) { _code.Add(ExtOp(op)); _code.Add(a); _code.Add(b); _code.Add(c); _code.Add(d); }

        int _lastAdd = -1; // position of the last `AddI32 v v step` / `AddI32Imm v v n` (for the loop back-edge peephole)

        /// <summary>The fused `v += step; if (v op limit) goto` for a compare-and-jump op, or -1.</summary>
        bool IsPlainElemF64(IndexExpr ix) => ix.ScriptGet == null && ix.Indexer == null && ix.Args.Count == 1 && Bind(ix) == TDouble && ix.Elem == TDouble && Bind(ix.Target) == typeof(double[]);

        static int FusedAddJump(int op, bool stepImm)
        {
            int d;
            if (op == Op.JLtI32) d = 0; else if (op == Op.JLtI32Imm) d = 1;
            else if (op == Op.JLeI32) d = 4; else if (op == Op.JLeI32Imm) d = 5;
            else if (op == Op.JGtI32) d = 8; else if (op == Op.JGtI32Imm) d = 9;
            else if (op == Op.JGeI32) d = 12; else if (op == Op.JGeI32Imm) d = 13;
            else return -1;
            // generated in the order: AddJ op, AddJ op Imm, AddImmJ op, AddImmJ op Imm (for Lt, Le, Gt, Ge)
            return Op.AddJLtI32 + d + (stepImm ? 2 : 0);
        }

        int _lastInc = -1; // position of the last IncI32 (for the loop back-edge peephole)
        int _barrier;      // code position of the last label; no fusion across it

        void EmitJump(int op, Label l, params int[] args)
        {
            // AddI32[Imm] a a step; J{Lt,Le,Gt,Ge}I32[Imm] a x t  =>  Add[Imm]J..I32[Imm] a step x t
            if (_lastAdd >= 0 && _lastAdd == _code.Count - 4 && _barrier <= _lastAdd && args.Length == 2
                && _code[_lastAdd + 1] == args[0] && _code[_lastAdd + 2] == args[0])
            {
                int fusedAdd = _code[_lastAdd] == Op.AddI64
                    ? (op == Op.JLeI64 ? Op.AddJLeI64 : op == Op.JLtI64 ? Op.AddJLtI64 : -1)
                    : FusedAddJump(op, _code[_lastAdd] == Op.AddI32Imm);
                if (fusedAdd >= 0)
                {
                    int step = _code[_lastAdd + 3];
                    _code.RemoveRange(_lastAdd, 4);
                    _lastAdd = _lastInc = -1;
                    _code.Add(fusedAdd); _code.Add(args[0]); _code.Add(step); _code.Add(args[1]);
                    if (l.Pos >= 0) _code.Add(l.Pos);
                    else { l.Patches.Add(_code.Count); _code.Add(0); }
                    return;
                }
            }
            // IncI32 a; J{Lt,Le}I32[Imm] a x t  =>  IncJ{Lt,Le}I32[Imm] a x t
            if (_lastInc >= 0 && _lastInc == _code.Count - 2 && _barrier <= _lastInc && args.Length == 2 && _code[_lastInc + 1] == args[0])
            {
                int fused = op switch
                {
                    Op.JLtI32 => Op.IncJLtI32,
                    Op.JLeI32 => Op.IncJLeI32,
                    Op.JLtI32Imm => Op.IncJLtI32Imm,
                    Op.JLeI32Imm => Op.IncJLeI32Imm,
                    _ => -1,
                };
                if (fused >= 0)
                {
                    _code.RemoveRange(_lastInc, 2);
                    op = fused;
                }
            }
            _lastInc = -1;
            if (op == Op.Jmp) _jmps.Add(_code.Count);
            _code.Add(op);
            foreach (var a in args) _code.Add(a);
            if (l.Pos >= 0) _code.Add(l.Pos);
            else { l.Patches.Add(_code.Count); _code.Add(0); }
        }

        void Mark(Label l)
        {
            l.Pos = _code.Count;
            _barrier = _code.Count;
            foreach (var p in l.Patches) _code[p] = l.Pos;
        }

        int PoolIndex(object? v)
        {
            if (v == null) { if (_poolNull < 0) { _poolNull = _pool.Count; _pool.Add(null); } return _poolNull; }
            if (_poolIndex.TryGetValue(v, out int i)) return i;
            i = _pool.Count;
            _pool.Add(v);
            _poolIndex.Add(v, i);
            return i;
        }

        /// <summary>Drops the pool's entries from n on (a compile thrown away).</summary>
        void TruncatePool(int n)
        {
            for (int i = n; i < _pool.Count; i++) if (_pool[i] is { } o) _poolIndex.Remove(o);
            if (_poolNull >= n) _poolNull = -1;
            _pool.RemoveRange(n, _pool.Count - n);
        }

        int Temp(Type t)
        {
            if (IsRef(t)) { int r = _ref++; if (_ref > _maxRef) _maxRef = _ref; if (_ref > _outerMaxRef) _outerMaxRef = _ref; return r; }
            int v = _val; _val += SlotBytes(t); if (_val > _maxVal) _maxVal = _val; if (_val > _outerMaxVal) _outerMaxVal = _val; return v;
        }

        HashSet<string>? _topEscaping; // the top level's names that escaping lambdas use (Declare pins them)
        readonly List<Local> _shadowed = new List<Local>(); // variables hidden by a later declaration of the same name

        Local Declare(string name, Type t, int pos)
        {
            // declaring a name again hides the earlier variable until the scope ends (CsLite allowed it)
            if (_locals.TryGetValue(name, out var hidden)) { _shadowed.Add(hidden); _locals.Remove(name); }
            string? en = null;
            if (t is ScriptEnumType se) { en = se.Name; t = TInt; } // (a foreach / lambda / out variable of a script enum: an int with its name)
            var l = new Local { Name = name, Type = t, LamDepth = _lamDepth, Enum = en };
            bool inCap = false;
            if (hidden == null && _inlineDepth == 0 && _recycleSlots != null && _recycleSlots.TryGetValue(name, out var rs) && rs.X >= 0 && IsScriptStruct(t)) { l.Slot = rs.X; l.Fixed = true; }
            else if (CapturedDecl(name) && CapSlot(IsRef(t), IsRef(t) ? 0 : SlotBytes(t)) is int cs && cs >= 0) { l.Slot = cs; if (!IsRef(t)) l.Size = SlotBytes(t); inCap = l.InCap = true; } // (CompilerClosures)
            else if (IsRef(t)) { l.Slot = _localRef++; if (_localRef > _maxRef) _maxRef = _localRef; }
            else { l.Slot = _localVal; l.Size = SlotBytes(t); _localVal += l.Size; if (_localVal > _maxVal) _maxVal = _localVal; }
            _val = Math.Max(_val, _localVal); _ref = Math.Max(_ref, _localRef);
            _outerMaxVal = Math.Max(_outerMaxVal, _localVal); _outerMaxRef = Math.Max(_outerMaxRef, _localRef);
            if (l.Fixed) { }
            else if (_envs.Count > 0) EnvDeclared(l, IsRef(t), inCap);
            else if (!inCap && _inlineDepth == 0 && _topEscaping != null && _topEscaping.Contains(name)) Pin(); // top level: one instance per run, its captured slots stay theirs (blocks, if, try, switch, for headers)
            _locals.Add(name, l);
            _scopeNames.Add(name);
            return l;
        }

        void EndStatement() { _val = _localVal; _ref = _localRef; }

        /// <summary>name for an existing slot (an inlined call's parameter); hides an earlier variable until the scope ends.</summary>
        void Alias(string name, Type t, int slot, string? enumName = null)
        {
            if (t is ScriptEnumType se) { enumName ??= se.Name; t = TInt; }
            if (_locals.TryGetValue(name, out var hidden)) { _shadowed.Add(hidden); _locals.Remove(name); }
            _locals.Add(name, new Local { Name = name, Type = t, Slot = slot, Alias = true, LamDepth = _lamDepth, Enum = enumName });
            _scopeNames.Add(name);
        }

        /// <summary>Ends the aliases declared since mark (no EndStatement: the temps of the statement stay in use).</summary>
        void PopAliases(int mark)
        {
            for (int i = _scopeNames.Count - 1; i >= mark; i--)
            {
                var l = _locals[_scopeNames[i]];
                _locals.Remove(l.Name);
                for (int k = _shadowed.Count - 1; k >= 0; k--)
                    if (_shadowed[k].Name == l.Name) { _locals[l.Name] = _shadowed[k]; _shadowed.RemoveAt(k); break; }
            }
            _scopeNames.RemoveRange(mark, _scopeNames.Count - mark);
        }

        /// <summary>Counts one iteration of the loop at pos when the engine limits them (MaxSteps).</summary>
        void Step(int pos)
        {
            if (_engine != null && _engine.MaxSteps > 0) { _code.Add(Op.Ext); _code.Add(Op.Step - Op.ExtBase); _code.Add(_engine.MaxSteps); _code.Add(pos); }
        }

        void EmitConst(int dst, object? v, Type t)
        {
            if (IsRef(t)) { Emit(Op.ConstRef, dst, PoolIndex(v)); return; }
            if (IsStruct(t))
            {
                if (v == null) { Emit(Op.ZeroBytes, dst, SlimBindings.SizeOf(t)); return; } // default(T)
                // a struct constant (decimal literal): a box in the pool, copied out
                int boxed = Temp(typeof(object));
                Emit(Op.ConstRef, boxed, PoolIndex(v));
                Emit(Op.Unbox, dst, boxed, PoolIndex(ScriptTypes.Erase(t)));
                return;
            }
            long bits = Bits(v!);
            if (Is32(t)) Emit(Op.Const4, dst, (int)bits);
            else Emit(Op.Const, dst, (int)bits, (int)(bits >> 32));
        }

        static object ConvertConst(object v, Type to)
        {
            int n = Num(to);
            unchecked
            {
                if (v is float || v is double)
                {
                    double d = v is float f ? f : (double)v;
                    switch (n)
                    {
                        case 1: return (sbyte)d; case 2: return (byte)d; case 3: return (short)d; case 4: return (ushort)d;
                        case 5: return (char)(int)d; case 6: return (int)d; case 7: return (uint)d; case 8: return (long)d;
                        case 9: return (ulong)d; case 10: return (float)d; case 11: return d;
                    }
                }
                else if (v is ulong ul && (n == 10 || n == 11)) return n == 10 ? (object)(float)ul : (double)ul;
                else
                {
                    long l = v switch
                    {
                        int i => i, long x => x, char c => c, uint ui => ui, ulong u => (long)u,
                        byte by => by, sbyte sb => sb, short sh => sh, ushort us => us,
                        _ => throw new InvalidOperationException(),
                    };
                    switch (n)
                    {
                        case 1: return (sbyte)l; case 2: return (byte)l; case 3: return (short)l; case 4: return (ushort)l;
                        case 5: return (char)l; case 6: return (int)l; case 7: return (uint)l; case 8: return l;
                        case 9: return (ulong)l; case 10: return (float)l; case 11: return (double)l;
                    }
                }
            }
            throw new InvalidOperationException();
        }

        static int ConvOp(Kind from, Kind to) => (from, to) switch
        {
            (Kind.I32, Kind.I64) => Op.I32ToI64,
            (Kind.I32, Kind.F32) => Op.I32ToF32,
            (Kind.I32, Kind.F64) => Op.I32ToF64,
            (Kind.I64, Kind.I32) => Op.I64ToI32,
            (Kind.I64, Kind.F32) => Op.I64ToF32,
            (Kind.I64, Kind.F64) => Op.I64ToF64,
            (Kind.F32, Kind.I32) => Op.F32ToI32,
            (Kind.F32, Kind.I64) => Op.F32ToI64,
            (Kind.F32, Kind.F64) => Op.F32ToF64,
            (Kind.F64, Kind.I32) => Op.F64ToI32,
            (Kind.F64, Kind.I64) => Op.F64ToI64,
            (Kind.F64, Kind.F32) => Op.F64ToF32,
            _ => throw new InvalidOperationException(),
        };

        void EmitMove(int dst, int src, Type t)
        {
            if (dst == src) return;
            if (IsRef(t)) { Emit(Op.MovRef, dst, src); return; }
            int n = IsStruct(t) ? SlimBindings.SizeOf(t) : 8; // exact: the destination may be a field inside a bigger struct
            if (Is32(t)) Emit(Op.Mov4, dst, src); // 4-byte values may live in struct fields: never write 8 bytes
            else if (n == 8) Emit(Op.Mov, dst, src);
            else if (n == 16) { Emit(Op.Mov2, dst, src); _code.Add(dst + 8); _code.Add(src + 8); _lastMov = -1; }
            else if (n == 12) Emit(Op.Mov12, dst, src);
            else Emit(Op.MovBytes, dst, src, n);
        }

        /// <summary>dst(to) = (to)src(from)</summary>
        void EmitConvert(int dst, int src, Type from, Type to)
        {
            if (from == to) { EmitMove(dst, src, to); return; }
            if (from is ScriptClassType rsc && !(to is ScriptClassType) && to != typeof(object) && rsc.Class.RelayFor(to) is string rf)
            {
                // a script object where its host base / interface is expected: its relay
                var rm = new MemberExpr { Pos = 0, Target = new HoleExpr { Type = from, Slot = src }, Name = rf };
                Bind(rm);
                Into(rm, dst);
                return;
            }
            if (from is ScriptClassType fsc && to.IsInterface && !(to is ScriptClassType) && fsc.Class.ImplementsHost(ScriptTypes.Erase(to)))
            {
                // a script object as a host interface its class lists: a host adapter calling its methods
                int ts = Temp(typeof(Type));
                EmitConst(ts, ScriptTypes.Erase(to), typeof(Type));
                EmitCallRaw(typeof(ScriptAdapters).GetMethod(nameof(ScriptAdapters.Wrap))!, null, new[] { src, ts }, dst);
                return;
            }
            if (to == TString)
            {
                if (from == TNull) { EmitMove(dst, src, to); return; }
                if (UserConversion(from, to, true) is System.Reflection.MethodInfo toStr) { EmitCallRaw(toStr, null, new[] { src }, dst); return; }
                if (IsRef(from)) { Emit(Op.ToStrRef, dst, src); return; }
                if (IsStruct(from) || from.IsEnum)
                {
                    int boxed = Temp(typeof(object));
                    Emit(Op.Box, boxed, src, PoolIndex(ScriptTypes.Erase(from)));
                    Emit(Op.ToStrRef, dst, boxed);
                    return;
                }
                if (from == TSByte || from == TShort)
                {
                    int wide = Temp(TInt);
                    Emit(from == TSByte ? Op.ToI8 : Op.ToI16, wide, src);
                    src = wide;
                }
                int op = from == TBool ? Op.ToStrBool : from == TChar ? Op.ToStrChar : from == TUInt ? Op.ToStrU32 : from == TULong ? Op.ToStrU64 : KindOf(from) switch
                {
                    Kind.I32 => Op.ToStrI32,
                    Kind.I64 => Op.ToStrI64,
                    Kind.F32 => Op.ToStrF32,
                    _ => Op.ToStrF64,
                };
                Emit(op, dst, src);
                return;
            }
            if (IsNullable(to) && !IsRef(from))
            {
                // T -> T?: the box of the value (converted to T first)
                var u = Nullable.GetUnderlyingType(to)!;
                int v = src;
                if (from != u) { v = Temp(u); EmitConvert(v, src, from, u); }
                Emit(Op.Box, dst, v, PoolIndex(ScriptTypes.Erase(u)));
                return;
            }
            if (IsNullable(from) && !IsRef(to) && Nullable.GetUnderlyingType(from) == to) { Emit(Op.Unbox, dst, src, PoolIndex(ScriptTypes.Erase(to))); return; }
            if (IsRef(from) && IsRef(to) && (IsBoxed(from) || IsBoxed(to)) && (to.IsAssignableFrom(from) || Nullable.GetUnderlyingType(from) == to || Nullable.GetUnderlyingType(to) == from))
            {
                EmitMove(dst, src, to); // a box stays the same box (boxing, T <-> T? of a boxed struct)
                return;
            }
            Kind kf = KindOf(from), kt = KindOf(to);
            if (kt == Kind.Ref && kf != Kind.Ref && IsBoxing(from, to)) { Emit(Op.Box, dst, src, PoolIndex(ScriptTypes.Erase(from))); return; }
            int nf = Num(Under(from)), nt = Num(Under(to));
            if (!(nf > 0 && nt > 0) && !StdImplicit(from, to) && UserConversion(from, to, true) is System.Reflection.MethodInfo conv)
            {
                var pt = Params(conv)[0].ParameterType;
                if (pt != from)
                {
                    int arg = Temp(pt);
                    EmitConvert(arg, src, from, pt);
                    src = arg;
                }
                EmitCallRaw(conv, null, new[] { src }, dst);
                return;
            }
            if (nf > 0 && nt > 0) EmitNumConvert(dst, src, nf, nt);
            else if (kf == Kind.Ref && kt != Kind.Ref) Emit(Op.Unbox, dst, src, PoolIndex(ScriptTypes.Erase(to))); // object -> a value type
            else if (kf == kt || IsRef(to)) EmitMove(dst, src, to);
            else Emit(ConvOp(kf, kt), dst, src);
        }

        /// <summary>Numeric conversion between the type indexes of <see cref="Num"/> (nf != nt unless an enum is involved).</summary>
        void EmitNumConvert(int dst, int src, int nf, int nt)
        {
            if (nf == nt) { Emit(nf >= 8 && nf != 10 ? Op.Mov : Op.Mov4, dst, src); return; }
            if (nf == 1 || nf == 3)
            {
                // sbyte / short slots: sign-extend the low bits first
                int op = nf == 1 ? Op.ToI8 : Op.ToI16;
                if (nt == 6) { Emit(op, dst, src); return; }
                int wide = Temp(TInt);
                Emit(op, wide, src);
                src = wide; nf = 6;
            }
            // source classes: int bits (2, 4, 5, 6), uint (7), long (8), ulong (9), float (10), double (11)
            switch (nt)
            {
                case 1: case 3: case 6: case 7:
                    if (nf <= 7) Emit(Op.Mov4, dst, src);
                    else if (nf <= 9) Emit(Op.I64ToI32, dst, src);
                    else if (nt != 7) Emit(nf == 10 ? Op.F32ToI32 : Op.F64ToI32, dst, src);
                    else Emit(nf == 10 ? Op.F32ToU32 : Op.F64ToU32, dst, src);
                    return;
                case 2: case 4: case 5:
                    if (nf <= 5 && nf <= nt && !(nf == 5 && nt == 4) && !(nf == 4 && nt == 5) && nf != 3 && nf != 1) { Emit(Op.Mov4, dst, src); return; } // byte -> ushort / char
                    if (nf >= 8)
                    {
                        Emit(nf <= 9 ? Op.I64ToI32 : nf == 10 ? Op.F32ToI32 : Op.F64ToI32, dst, src);
                        src = dst;
                    }
                    if (nt == 2) Emit(Op.AndI32Imm, dst, src, 255);
                    else Emit(Op.ToChar, dst, src);
                    return;
                case 8: case 9:
                    if (nf < 7) Emit(Op.I32ToI64, dst, src);
                    else if (nf == 7) Emit(Op.U32ToI64, dst, src);
                    else if (nf <= 9) Emit(Op.Mov, dst, src);
                    else if (nt == 8) Emit(nf == 10 ? Op.F32ToI64 : Op.F64ToI64, dst, src);
                    else Emit(nf == 10 ? Op.F32ToU64 : Op.F64ToU64, dst, src);
                    return;
                case 10:
                    Emit(nf < 7 ? Op.I32ToF32 : nf == 7 ? Op.U32ToF32 : nf == 8 ? Op.I64ToF32 : nf == 9 ? Op.U64ToF32 : Op.F64ToF32, dst, src);
                    return;
                default:
                    Emit(nf < 7 ? Op.I32ToF64 : nf == 7 ? Op.U32ToF64 : nf == 8 ? Op.I64ToF64 : nf == 9 ? Op.U64ToF64 : Op.F32ToF64, dst, src);
                    return;
            }
        }

        /// <summary>Emits a rare instruction as `Ext sub`; returns the opcode to write.</summary>
        int ExtOp(int op)
        {
            if (op < Op.ExtBase) return op;
            _code.Add(Op.Ext);
            return op - Op.ExtBase;
        }

        // ---- binding ----

        /// <summary>A name ResolveType reads back as t (System.Int32, System.Collections.Generic.List&lt;System.Byte&gt;, T[]).</summary>
        static string TypeNameOf(Type t)
        {
            if (t.IsArray) return TypeNameOf(t.GetElementType()!) + "[]";
            if (!t.IsGenericType) return t.FullName!.Replace('+', '.');
            var d = t.GetGenericTypeDefinition().FullName!;
            if (t is ScriptGenericType { Names: { } names } sg) // (int a, int b): "System.ValueTuple<int#a,int#b>" (Parser.TupleTypeName)
                return d.Substring(0, d.IndexOf('`')) + "<" + string.Join(",", System.Linq.Enumerable.Select(sg.Args, (a, i) => TypeNameOf(a) + (names[i] is string n ? "#" + n : ""))) + ">";
            return d.Substring(0, d.IndexOf('`')) + "<" + string.Join(",", Array.ConvertAll(t.GetGenericArguments(), TypeNameOf)) + ">";
        }

        static bool IsScriptStruct(Type? t) => t is ScriptClassType { Class: { IsStruct: true, Value: null } }; // (a value struct's copies are moves)

        /// <summary>Whether e names a place (a variable, field, element) whose struct value is shared unless copied.</summary>
        static bool IsStructPlace(Expr e) => e switch
        {
            NameExpr or MemberExpr or IndexExpr or HoleExpr => !(e is HoleExpr),
            CastExpr c => IsStructPlace(c.Operand),
            CondExpr c => IsStructPlace(c.Then) || IsStructPlace(c.Else),
            _ => false,
        };

        /// <summary>
        /// A value stored into a struct place: a copy of a place's value; null / default: a zero value.
        /// into: the local variable it goes into (null: a field / element / argument the caller decides on): no copy when
        /// neither that variable nor the place's root is changed in place in this function (CompilerStructs).
        /// </summary>
        Expr StructValue(Expr e, Type target, string? into = null)
        {
            // `default` (parsed as null) for a value struct: its zero value
            if (target is ScriptClassType { Class: { Value: { } } } && e is LitExpr { Value: null }) { var z = new TypeExpr { Pos = e.Pos, T = target, Default = true }; Bind(z); return z; }
            if (!IsScriptStruct(target)) return e;
            if (e is LitExpr { Value: null } || e is TypeExpr { Default: true }) { var z = new StructCopyExpr { Pos = e.Pos, New = (ScriptClassType)target }; Bind(z); return z; }
            if (!IsScriptStruct(Bind(e)) || !IsStructPlace(e)) return e;
            if (into != null && !_inPlace.Contains(into) && Root(e) is string r && !_inPlace.Contains(r) && !(e is CondExpr)) return e;
            var c = new StructCopyExpr { Pos = e.Pos, Operand = e };
            Bind(c);
            return c;
        }

        /// <summary>Whether a script class's base list names the interface (a loop: a lambda here would make Bind allocate a closure on every call).</summary>
        bool ListsInterface(List<string> bases, Type to)
        {
            foreach (var b in bases) if (b == to.Name || b == to.FullName || ResolveType(b) == to) return true;
            return false;
        }

        /// <summary>
        /// The operand a chain grows on (`1 + 1 + 1`: the left one; `a.F().G()` / `a[0][0]`: the receiver), when it is an
        /// expression of the same kinds: these are bound first.
        /// </summary>
        static Expr? Spine(Expr e)
        {
            var c = e switch
            {
                BinaryExpr b => b.Left,
                CallExpr { Callee: MemberExpr m } => m.Target,
                MemberExpr m => m.Target,
                IndexExpr ix => ix.Target,
                _ => null,
            };
            return c is BinaryExpr || c is CallExpr || c is IndexExpr || c is MemberExpr { Target: CallExpr } ? c : null;
        }

        /// <summary>
        /// Binds a chain from its far end up (each node then finds its operand bound): a chain of any length takes a
        /// few frames of the stack instead of one Bind + BindBinary / BindCall per link.
        /// </summary>
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        void BindSpine(Expr e)
        {
            var chain = new List<Expr>();
            for (Expr? x = e; x != null && x.Type == null; x = Spine(x)) chain.Add(x);
            for (int i = chain.Count - 1; i >= 0; i--) Bind(chain[i]);
        }

        // (each kind of expression binds in a method of its own: Bind's frame stays small, so a deep expression
        // takes less of the stack per level: docs/PERF_NOTES.md)
        Type Bind(Expr e)
        {
            if (e.Type != null) return e.Type;
            var t = BindRaw(e);
            if (t is ScriptEnumType se) { if (EnumOfNode(e) == null) SetEnum(e, se.Name); e.Type = t = TInt; } // a value of a script enum (List<Kind>'s element): an int with the enum's name
            return t;
        }

        Type BindRaw(Expr e)
        {
            EnoughStack(e.Pos);
            if (Spine(e) is Expr inner && inner.Type == null && Spine(inner) != null) BindSpine(inner);
            if (_checked) switch (e) { case BinaryExpr cb: cb.Checked = true; break; case UnaryExpr cu: cu.Checked = true; break; case CastExpr cc: cc.Checked = true; break; }
            switch (e)
            {
                case NameExpr n:
                    return BindOfNameExpr(n);
                case MemberExpr me:
                    return BindMember(me);
                case CallExpr aw when IsAwait(aw): // (CompilerAsync)
                    return BindAwait(aw);
                case CallExpr { Callee: MemberExpr { Name: "ToString" } tsm, Args: { Count: 0 } } ets when Bind(tsm.Target) == TInt && EnumOf(tsm.Target) != null:
                    ets.EnumStr = true; // E.A.ToString(): the member's name
                    return ets.Type = TString;
                case CallExpr ce2:
                    return BindOfCallExpr(ce2);
                case StructCopyExpr sce:
                    return sce.Type = sce.New ?? Bind(sce.Operand!);
                case NewExpr ne:
                    return BindNew(ne);
                case IndexExpr ix:
                    return BindIndex(ix);
                case SpanExpr se:
                    return se.Type = Bind(se.Materialize());
                case TupleExpr tu:
                    return BindOfTupleExpr(tu);
                case SpanArgExpr sa:
                    Bind(sa.Src);
                    return sa.Type = sa.SpanType;
                case SwitchExpr se:
                    return BindSwitch(se);
                case ThrowExpr te:
                    return BindOfThrowExpr(te); // a span where a value is needed: a copy
                case SpanCheckExpr sc:
                    foreach (var x in new[] { sc.Start, sc.Len, sc.N })
                        if (!ImplicitlyConvertible(Bind(x), TInt)) throw new SlimCsException("Slice の引数は int にしてください", x.Pos);
                    return sc.Type = TInt;
                case SpanIndexExpr si:
                    if (!ImplicitlyConvertible(Bind(si.Index), TInt)) throw new SlimCsException("Span の添字は int にしてください", si.Pos);
                    Bind(si.Off); Bind(si.Len);
                    return si.Type = TInt;
                case LambdaExpr lam:
                    return lam.Type = lam.DelegateType ??= NaturalLambdaType(lam);
                case NamedArgExpr nae:
                    throw new SlimCsException($"名前付き引数 {nae.Name}: はこの呼び出しでは使えません", nae.Pos);
                case RefArgExpr ra:
                    if (ra.Operand == null) throw new SlimCsException("out の変数の宣言は、メソッドの引数にだけ書けます", ra.Pos);
                    return ra.Type = Bind(ra.Operand);
                case NewArrayExpr na:
                    return BindNewArray(na);
                case UnaryExpr u:
                    return BindOfUnaryExpr(u);
                case BinaryExpr b:
                    return BindBinary(b);
                case AssignExpr a:
                    return BindOfAssignExpr(a);
                case CondExpr c:
                    return BindOfCondExpr(c);
                case IsExpr ie:
                    return BindIs(ie);
                case TypeExpr te:
                    te.T ??= !te.Default && te.TName!.Contains("`") && ResolveType(te.TName) is { IsGenericTypeDefinition: true } gd ? gd : ResolveTypeOrThrow(te.TName!, te.Pos); // typeof(List<>)
                    return te.Type = te.Default ? te.T : typeof(Type);
                case HoleExpr h:
                    return h.Type!;
                case NullCondExpr nc:
                    return BindOfNullCondExpr(nc);
                case CastExpr ce:
                    return BindOfCastExpr(ce);
                case CheckedExpr ck:
                {
                    bool was = _checked; _checked = ck.On;
                    try { return ck.Type = Bind(ck.Operand); } finally { _checked = was; }
                }
            }
            throw new InvalidOperationException(e.GetType().Name);
        }

        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        Type BindOfNameExpr(NameExpr n)
        {
            if (!_locals.TryGetValue(n.Name, out var l) && !_globals.TryGetValue(n.Name, out l)) return BindNonLocalName(n);
            if (l.Pending != null) throw new SlimCsException("ラムダの引数の型が決まりません (呼び出しの引数から決めます)", n.Pos);
            // a lambda that reads or writes a variable of the code around it: the script then gets a frame of its own for
            // every run (like a C# closure), so a delegate that outlives the run keeps its variables
            if (l.LamDepth < _lamDepth && l.Global == null && l.Func == null) _captures = true;
            n.Local = l;
            return n.Type = l.Type;
        }

        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        Type BindOfCallExpr(CallExpr ce2)
        {
            var ct = BindCall(ce2);
            if (ce2.Branches != null) { foreach (var (_, bc) in ce2.Branches) Bind(bc); Bind(ce2.Fallback!); }
            // struct arguments are copies (a method's receiver is not)
            var cp = (ce2.Callee as NameExpr)?.Local?.Func?.CopyParam;
            for (int i = ce2.HasThis ? 1 : 0; i < ce2.Args.Count; i++)
                if (IsScriptStruct(ce2.Args[i].Type) && IsStructPlace(ce2.Args[i]) && (cp == null || i >= cp.Length || cp[i])) { Snap(ce2); ce2.Args[i] = StructValue(ce2.Args[i], ce2.Args[i].Type!); }
            return ct;
        }

        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        Type BindOfTupleExpr(TupleExpr tu)
        {
            if (tu.Elems.Count > 7 && !(tu.Elems.Count == 8 && tu.Elems[7] is TupleExpr { IsRest: true }))
            {
                // 8 or more: (a..g, (h, ..)) as ValueTuple<.., TRest> (Rest; the same tree each pass)
                var inner = new TupleExpr { Pos = tu.Pos, IsRest = true, Elems = tu.Elems.GetRange(7, tu.Elems.Count - 7), Names = tu.Names?.GetRange(7, tu.Names.Count - 7) };
                if (tu.Target != null && tu.Target.GetGenericArguments() is { Length: 8 } tta) inner.Target = tta[7];
                tu.Elems = tu.Elems.GetRange(0, 7); tu.Elems.Add(inner);
                if (tu.Names != null) { tu.Names = tu.Names.GetRange(0, 7); tu.Names.Add(null); }
            }
            if (tu.Names == null || tu.Names.Contains(null))
            {
                // (a, x.b): the element names a and b, as C# infers them (not ItemK, not twice)
                var inf = new List<string?>();
                for (int i = 0; i < tu.Elems.Count; i++)
                    inf.Add(tu.Names?[i] ?? (tu.Elems[i] is NameExpr { Name: var en } && en.IndexOf('.') < 0 && en.IndexOf('`') < 0 && en.IndexOf('$') < 0 ? en : tu.Elems[i] is MemberExpr { Name: var mn } ? mn : null));
                for (int i = 0; i < inf.Count; i++)
                    if (inf[i] is string nm && (nm.StartsWith("Item", StringComparison.Ordinal) || nm == "Rest" || inf.FindAll(x => x == nm).Count > 1) && tu.Names?[i] == null) inf[i] = null;
                if (inf.Exists(x => x != null) && !(tu.Names == null && inf.TrueForAll(x => x == null))) tu.Names = inf;
            }
            var ets = new string[tu.Elems.Count];
            var n = new NewExpr { Pos = tu.Pos, Hole = new HoleExpr { Pos = tu.Pos }, Init = new List<Expr>() };
            for (int i = 0; i < ets.Length; i++)
            {
                var et = Bind(tu.Elems[i]);
                if (et == TNull) et = typeof(object); // (f, null): an object there (a target type would say more)
                if (et == TVoid || IsMarker(et)) throw new SlimCsException("タプルの要素の型が決まりません", tu.Elems[i].Pos);
                ets[i] = TypeNameOf(ScriptTypes.Erase(et)) + (tu.Names?[i] is string en ? "#" + en : "");
                n.Init.Add(new AssignExpr { Pos = tu.Pos, Op = "=", Target = new MemberExpr { Pos = tu.Pos, Target = n.Hole, Name = i == 7 ? "Rest" : "Item" + (i + 1) }, Value = tu.Elems[i] });
            }
            if (tu.Target != null && tu.Target.GetGenericArguments() is var tga && tga.Length == ets.Length)
            {
                bool fits = true;
                for (int i = 0; i < ets.Length && fits; i++) fits = tu.Elems[i].Type is Type et && (et == TNull ? !tga[i].IsValueType : ImplicitlyConvertible(et, tga[i])) && IsRef(et) == IsRef(tga[i]);
                if (fits) for (int i = 0; i < ets.Length; i++) ets[i] = TypeNameOf(ScriptTypes.Erase(tga[i])) + (tu.Names?[i] is string tn ? "#" + tn : "");
            }
            n.TypeName = "System.ValueTuple<" + string.Join(",", ets) + ">";
            tu.New = n;
            return tu.Type = Bind(n);
        }

        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        Type BindOfThrowExpr(ThrowExpr te)
        {
            CheckThrown(te.Value);
            return te.Type = TNull;
        }

        /// <summary>A thrown value: an Exception, null, or a script class deriving from one (its relay is thrown); true for that last.</summary>
        bool CheckThrown(Expr value)
        {
            var tt = Bind(value);
            bool scriptEx = tt is ScriptClassType tsc && tsc.Class.RelayFor(typeof(Exception)) != null;
            if (!typeof(Exception).IsAssignableFrom(tt) && tt != TNull && !scriptEx) throw new SlimCsException($"throw できるのは Exception だけです ({Name(tt)})", value.Pos);
            return scriptEx;
        }

        /// <summary>Throw value (a script exception: its relay).</summary>
        void EmitThrow(Expr value, int pos)
        {
            Emit(Op.Throw, CheckThrown(value) ? AnyAs(value, typeof(Exception)) : Any(value));
            MarkPos(pos);
            _ehOps = true;
        }

        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        Type BindOfUnaryExpr(UnaryExpr u)
        {
            var t = Bind(u.Operand);
            switch (u.Op)
            {
                case "-":
                case "+":
                    if (!IsNumeric(t) || (u.Op == "-" && t == TULong)) break;
                    return u.Type = u.Op == "-" && t == TUInt ? TLong : UProm(t);
                case "!":
                    if (t != TBool) break;
                    return u.Type = TBool;
                case "~":
                    if (!IsIntegral(t)) break;
                    return u.Type = UProm(t);
                case "++":
                case "--":
                    if (t is ScriptClassType && ScriptOperator(t, u.Op == "++" ? "op_Increment" : "op_Decrement") is string incf)
                    {
                        // x++ of a script class: x = op_Increment(x)
                        var call = new CallExpr { Pos = u.Pos, Callee = new NameExpr { Pos = u.Pos, Name = incf } };
                        call.Args.Add(u.Operand);
                        u.Compound = new AssignExpr { Pos = u.Pos, Op = "=", Target = u.Operand, Value = call };
                        Bind(u.Compound);
                        return u.Type = t;
                    }
                    if (!IsNumeric(t) && !t.IsEnum) break;
                    if (u.Operand is NameExpr un && un.Local != null && un.Local.ReadOnly)
                        throw new SlimCsException(un.Local.Global != null ? $"'{un.Name}' には代入できません (ホストから渡された値は読むだけです。新しい変数は var で宣言します)" : $"'{un.Name}' には代入できません", u.Pos);
                    if (!TryPlace(u.Operand, out _) && !(u.Operand is IndexExpr))
                    {
                        // a field / property of an object (or a narrow struct field): x.f++ is x.f += 1
                        if (!(u.Operand is MemberExpr um && (um.M!.Kind == MemberKind.Field || um.M.Kind == MemberKind.ScriptField || um.M.Kind == MemberKind.ScriptProperty || um.M.Kind == MemberKind.Property || um.M.Kind == MemberKind.StructField)))
                            throw new SlimCsException("代入できない式です", u.Pos);
                        Writable(u.Operand, u.Pos);
                        u.Compound = new AssignExpr { Pos = u.Pos, Op = u.Op == "++" ? "+=" : "-=", Target = u.Operand, Value = new LitExpr { Pos = u.Pos, Value = 1, Type = TInt } };
                        Bind(u.Compound);
                    }
                    return u.Type = t;
            }
            if (u.Op == "-" && t.GetMethod("op_UnaryNegation", new[] { t }) is System.Reflection.MethodInfo neg) { u.OpMethod = neg; return u.Type = neg.ReturnType; }
            throw new SlimCsException($"{u.Op}{Name(t)} は計算できません", u.Pos);
        }

        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        /// <summary>The host event m names (an instance's or a type's), or null.</summary>
        System.Reflection.EventInfo? HostEvent(MemberExpr m)
        {
            var ot = Bind(m.Target);
            Type? owner = ot == TTypeRef ? (m.Target as NameExpr)?.M?.StaticType ?? (m.Target as MemberExpr)?.M?.StaticType : ot;
            if (owner == null || owner is ScriptClassType || IsMarker(owner)) return null;
            return owner.GetEvent(m.Name, System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Static);
        }

        Type BindOfAssignExpr(AssignExpr a)
        {
            if (a.Target is NameExpr rn && !_locals.ContainsKey(rn.Name) && !_globals.ContainsKey(rn.Name) && RelayName(rn) is MemberExpr rvia)
            {
                Undo(UndoKind.AssignTarget, a, a.Target);
                a.Target = rvia; // Hp = 3 in a class with a host base: the relay's
            }
            if (a.Target is NameExpr an && !_locals.ContainsKey(an.Name) && !_globals.ContainsKey(an.Name) && ResolveType(an.Name) == null)
                throw new SlimCsException($"'{an.Name}' が見つかりません (新しい変数は var で宣言します)", an.Pos);
            if ((a.Op == "+=" || a.Op == "-=") && a.Target is MemberExpr em && HostEvent(em) is System.Reflection.EventInfo ev)
            {
                // obj.E += h / Type.E -= h of a host event: obj.add_E(h) / Type.remove_E(h)
                a.ScriptSet = new CallExpr { Pos = a.Pos, Callee = new MemberExpr { Pos = em.Pos, Target = em.Target, Name = (a.Op == "+=" ? "add_" : "remove_") + ev.Name } };
                a.ScriptSet.Args.Add(a.Value);
                Bind(a.ScriptSet);
                return a.Type = TVoid;
            }
            var tt = Bind(a.Target);
            if (a.Target is IndexExpr { ScriptGet: { } sg } six)
            {
                // x[i] = v / x[i] op= v of a script indexer: set_Item(x, i, v) (op=: with get_Item(x, i) op v)
                _ = ((ScriptClassType)six.Target.Type!).Class.MethodOwner("set_Item") ?? throw new SlimCsException("このインデクサには set がありません", a.Pos);
                Expr v = a.Op == "=" ? a.Value : new CastExpr { Pos = a.Pos, To = tt, Operand = new BinaryExpr { Pos = a.Pos, Op = a.Op.Substring(0, a.Op.Length - 1), Left = sg, Right = a.Value } };
                a.ScriptSet = new CallExpr { Pos = a.Pos, Callee = new MemberExpr { Pos = a.Pos, Target = six.Target, Name = "set_Item" } };
                a.ScriptSet.Args.AddRange(six.Args); a.ScriptSet.Args.Add(v);
                Bind(a.ScriptSet);
                return a.Type = tt;
            }
            if (a.Target is MemberExpr tm && !(tm.M!.Kind == MemberKind.StructField || tm.M.Kind == MemberKind.Field || tm.M.Kind == MemberKind.ScriptField || tm.M.Kind == MemberKind.ScriptProperty || tm.M.Kind == MemberKind.Property))
                throw new SlimCsException($"'{tm.Name}' には代入できません", a.Pos);
            Writable(a.Target, a.Pos);
            if (a.Target is NameExpr tn && (tn.Local == null || tn.Local.ReadOnly)) throw new SlimCsException((tn.Local?.Global != null ? $"'{tn.Name}' には代入できません (ホストから渡された値は読むだけです。新しい変数は var で宣言します)" : $"'{tn.Name}' には代入できません"), a.Pos);
            if ((a.Op == "+=" || a.Op == "-=" || a.Op == "??=") && typeof(Delegate).IsAssignableFrom(tt)) TargetLambda(a.Value, tt); // e += x => .., f ??= x => ..
            if (a.Op == "=")
            {
                if (a.Value is MemberExpr && ScriptMethodGroup(a.Value, tt) is LambdaExpr mgl) { Undo(UndoKind.AssignValue, a, a.Value); a.Value = mgl; }
                TargetLambda(a.Value, tt);
                Undo(UndoKind.AssignValue, a, a.Value);
                a.Value = StructValue(a.Value, tt, a.Target is NameExpr { Local: { } } atn ? atn.Name : null);
                var vt = Bind(a.Value);
                if (!ImplicitlyConvertible(vt, tt) && !ConstFits(a.Value, tt)) throw new SlimCsException((a.Target is MemberExpr am ? $"{Name(vt)} を {Name(tt)} 型の '{am.Name}' に代入できません" : a.Target is NameExpr ? $"{Name(vt)} を {Name(tt)} の変数に入れられません (暗黙の変換がありません。キャストを書きます)" : $"{Name(vt)} を配列の要素に代入できません ({Name(tt)})"), a.Target is MemberExpr ? a.Target.Pos : a.Pos);
            }
            else
            {
                var bin = new BinaryExpr { Pos = a.Pos, Op = a.Op.Substring(0, a.Op.Length - 1), Left = a.Target, Right = a.Value, Checked = _checked };
                var bt = BindBinary(bin);
                // C#: x op= y needs y to convert implicitly to x's type (int += double is an error), except shifts
                var rt = Bind(a.Value);
                bool rightFits = bin.Op == "<<" || bin.Op == ">>" || tt == TString || bin.OpMethod != null || bin.ScriptOp != null || bin.Lifted != null
                    || ImplicitlyConvertible(rt, tt) || ConstFits(a.Value, tt);
                if (!rightFits) throw new SlimCsException($"{Name(rt)} を {Name(tt)} の変数に複合代入できません (暗黙の変換がありません)", a.Pos);
                if (!ExplicitlyConvertible(bt, tt) || (bt == TString) != (tt == TString) || (IsStruct(tt) && bt != tt))
                    throw new SlimCsException($"{Name(bt)} を {Name(tt)} の変数に複合代入できません (暗黙の変換がありません)", a.Pos);
                a.Compound = bin;
            }
            return a.Type = tt;
        }

        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        Type BindOfCondExpr(CondExpr c)
        {
            if (Bind(c.Cond) != TBool) throw new SlimCsException("条件は bool でなければなりません", c.Cond.Pos);
            if (c.Then is LambdaExpr && !(c.Else is LambdaExpr)) TargetLambda(c.Then, Bind(c.Else)); // cond ? x => .. : (Func<..>)..: the other arm's type
            var ta = Bind(c.Then);
            if (c.Else is LambdaExpr) TargetLambda(c.Else, ta);
            var tb = Bind(c.Else);
            if (c.Else is ThrowExpr && !(c.Then is ThrowExpr)) return c.Type = ta; // a ? b : throw e
            if (c.Then is ThrowExpr && !(c.Else is ThrowExpr)) return c.Type = tb;
            if (ImplicitlyConvertible(tb, ta) || ConstFits(c.Else, ta)) return c.Type = ta;
            if (ImplicitlyConvertible(ta, tb) || ConstFits(c.Then, tb)) return c.Type = tb;
            if ((c.Then is LitExpr { IsDefault: true } && tb.IsValueType && !IsMarker(tb)) || (c.Else is LitExpr { IsDefault: true } && ta.IsValueType && !IsMarker(ta)))
            {
                // c ? x : default: default(T) of x's type
                if (c.Then is LitExpr { IsDefault: true }) { Undo(UndoKind.CondThen, c, c.Then); c.Then = new TypeExpr { Pos = c.Then.Pos, Default = true, T = tb }; Bind(c.Then); return c.Type = tb; }
                Undo(UndoKind.CondElse, c, c.Else); c.Else = new TypeExpr { Pos = c.Else.Pos, Default = true, T = ta }; Bind(c.Else); return c.Type = ta;
            }
            if ((ta == TNull) != (tb == TNull) && (ta == TNull ? tb : ta) is Type vt && vt.IsValueType && Nullable.GetUnderlyingType(vt) == null && !IsMarker(vt) && vt != TVoid)
            {
                // c ? null : 3: int? (as C#'s target type would)
                var nt = Generic(typeof(Nullable<>), ScriptTypes.Erase(vt));
                if (ta == TNull) { Undo(UndoKind.CondElse, c, c.Else); c.Else = new CastExpr { Pos = c.Else.Pos, To = nt, Operand = c.Else }; }
                else { Undo(UndoKind.CondThen, c, c.Then); c.Then = new CastExpr { Pos = c.Then.Pos, To = nt, Operand = c.Then }; }
                Bind(c.Then); Bind(c.Else);
                return c.Type = nt;
            }
            if (ta is ScriptClassType ca && tb is ScriptClassType cb)
                for (var b = ca.Class.Base; b != null; b = b.Base)
                    if (cb.Class.Is(b)) return c.Type = b.StaticType; // two script classes: their nearest common base (as C#'s target type would)
            if (!ScriptTypes.IsScript(ta) && !ScriptTypes.IsScript(tb) && ta.IsClass && tb.IsClass && ta != TNull && tb != TNull)
                for (var b = ta.BaseType; b != null && b != typeof(object); b = b.BaseType)
                    if (b.IsAssignableFrom(tb)) return c.Type = b; // two host classes: alike
            if (!ScriptTypes.IsScript(ta) && !ScriptTypes.IsScript(tb) && IsRef(ta) && IsRef(tb) && ta != TNull && tb != TNull)
            {
                // T[] and List<T>: their most derived common interface (IList<T>)
                Type? best = null;
                foreach (var i in ta.GetInterfaces())
                    if (i.IsAssignableFrom(tb) && (best == null || best.IsAssignableFrom(i) || i.IsGenericType && !best.IsGenericType)) best = i; // (a generic one first)
                if (best != null) return c.Type = best;
            }
            throw new SlimCsException($"{Name(ta)} と {Name(tb)} の型が合いません", c.Pos);
        }

        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        Type BindOfNullCondExpr(NullCondExpr nc)
        {
            var tt = Bind(nc.Target);
            if (!IsRef(tt) || IsMarker(tt) || tt == TNull) throw new SlimCsException("?. は参照型の値にしか使えません", nc.Pos);
            nc.Hole.Type = tt;
            var at = Bind(nc.Access);
            if (IsMarker(at)) throw new SlimCsException("値のない式です", nc.Pos);
            // a value-typed result is a Nullable<T>
            return nc.Type = IsRef(at) ? (IsBoxedStruct(at) ? Generic(typeof(Nullable<>), at) : at) : at == TVoid ? TVoid : Generic(typeof(Nullable<>), at);
        }

        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        Type BindOfCastExpr(CastExpr ce)
        {
            if (ce.To == null) ce.To = ResolveTypeOrThrow(ce.ToName!, ce.Pos);
            ce.Enum ??= EnumTag(ce.ToName);
            TargetLambda(ce.Operand, ce.To); // (Func<int, int>)(x => x + 1)
            var t = Bind(ce.Operand);
            // (Enemy)goblin of a class with a relay for Enemy: its relay (EmitConvert)
            if (t is ScriptClassType rsc && !(ce.To is ScriptClassType) && ce.To != typeof(object) && rsc.Class.RelayFor(ce.To) != null) return ce.Type = ce.To;
            // a script object cast to a host interface its class lists (`class P : IDisposable`): stays the class, so
            // the interface's methods are the class's own (`((IDisposable)p).Dispose()` of a using statement)
            if (t is ScriptClassType sct && ce.To.IsInterface && _classBases.TryGetValue(sct, out var bases)
                && ListsInterface(bases, ce.To))
                return ce.Type = ce.To = t;
            if (ce.To is ScriptClassType rct && rct.Class.AllRelays().GetEnumerator().MoveNext() && !(t is ScriptClassType) && IsRef(t) && t != TNull)
            {
                // (Goblin)enemy of a host value: the relay's script object
                var op0 = ce.Operand; Undo(UndoKind.CastOperand, ce, op0);
                ce.Operand = new CallExpr { Pos = ce.Pos, Callee = new MemberExpr { Pos = ce.Pos, Target = new NameExpr { Pos = ce.Pos, Name = "SlimCs.ScriptRelays" }, Name = "Unwrap" }, Args = { op0 } };
                t = Bind(ce.Operand);
            }
            if (!ExplicitlyConvertible(t, ce.To)) throw new SlimCsException($"{Name(t)} を {Name(ce.To)} にキャストできません", ce.Operand.Pos);
            return ce.Type = ce.To;
        }

        /// <summary>A switch expression: the arms' tests are bools on Hole; the result is the type every arm's value converts to.</summary>
        Type BindSwitch(SwitchExpr se)
        {
            var st = Bind(se.Subject);
            if (st == TVoid || IsMarker(st)) throw new SlimCsException("値のない式です", se.Subject.Pos);
            se.Hole.Type = st;
            se.ArmLocals = new Local?[se.Arms.Count];
            Type? rt = null;
            bool sawNull = false;
            for (int i = 0; i < se.Arms.Count; i++)
            {
                var (test, guard, value, decl, declType, pos) = se.Arms[i];
                if (test != null && Bind(test) != TBool) throw new SlimCsException("このパターンは値と比べられません", pos);
                int mark = PushScope();
                if (decl != null)
                {
                    var dt = declType == null ? st : ResolveTypeOrThrow(declType, pos);
                    if (declType != null && !IsRef(dt) && dt != st)
                    {
                        // int i => ..: i is the value unboxed into a temp (set when the code is emitted)
                        var cast = new CastExpr { Pos = pos, To = dt, Operand = se.Hole };
                        Bind(cast);
                        (se.ArmCasts ??= new CastExpr?[se.Arms.Count])[i] = cast;
                    }
                    Alias(decl, dt, -1);
                    se.ArmLocals[i] = _locals[decl];
                }
                if (guard != null && Bind(guard) != TBool) throw new SlimCsException("when の条件は bool でなければなりません", guard.Pos);
                var vt = Bind(value);
                PopAliases(mark);
                if (value is ThrowExpr) continue;
                if (vt == TVoid || IsMarker(vt)) throw new SlimCsException("値のない式です", value.Pos);
                if (vt == TNull) { sawNull = true; continue; }
                if (rt == null || ImplicitlyConvertible(rt, vt) && !ImplicitlyConvertible(vt, rt)) rt = vt;
                else if (!ImplicitlyConvertible(vt, rt) && !ConstFits(value, rt)) throw new SlimCsException($"switch 式の腕の型が合いません ({Name(rt)} と {Name(vt)})", value.Pos);
            }
            if (rt == null) rt = sawNull ? typeof(object) : throw new SlimCsException("switch 式に値の腕がありません", se.Pos);
            if (sawNull && !IsRef(rt)) throw new SlimCsException($"null は {Name(rt)} の腕にできません", se.Pos);
            return se.Type = rt;
        }

        static Type NonNullable(Type t) => t is ScriptGenericType sg && Nullable.GetUnderlyingType(sg.UnderlyingSystemType) != null ? sg.Args[0] : Nullable.GetUnderlyingType(t) ?? t;

        Type BindIs(IsExpr ie)
        {
            var ot = Bind(ie.Operand);
            var t = ie.T ??= ie.TName == null ? NonNullable(ot) : ResolveTypeOrThrow(ie.TName, ie.Pos); // (no type: `{ .. } m`, m of the operand's type; of a T?: a T)
            if (ot == TVoid || IsMarker(ot)) throw new SlimCsException("値のない式です", ie.Pos);
            if (ie.As)
            {
                if (!IsRef(t)) throw new SlimCsException($"as の型は参照型でなければなりません ({Name(t)})", ie.Pos);
                if (!IsRef(ot)) throw new SlimCsException($"as は参照型の値にしか使えません ({Name(ot)})", ie.Pos);
                return ie.Type = t;
            }
            if (ie.DeclName != null)
            {
                if (!IsRef(ot) && !ie.Var && !ie.Not && t == ot) ie.Var = true; // n is int k of an int: always true, k = n
                if (!IsRef(ot) && !ie.Var) throw new SlimCsException($"is で変数に受けられるのは参照型の値だけです ({Name(ot)})", ie.Pos);
                // locals live below the temps: a declaration after temps were taken would overlap them
                if (_val != _localVal || _ref != _localRef) throw new SlimCsException("ここでは is の変数は使えません (先に変数を宣言します)", ie.Pos);
                ie.Decl = Declare(ie.DeclName, t, ie.Pos);
            }
            return ie.Type = TBool;
        }

        void IntoIs(IsExpr ie, int dst)
        {
            var ot = ie.Operand.Type!;
            var t = ie.T!;
            if (dst < 0) dst = Temp(ie.Type!);
            if (ie.As) { Emit(Op.AsRef, dst, Any(ie.Operand), PoolIndex(t)); return; }
            if (ie.Var) { IntoAs(ie.Operand, ie.Decl!.Slot, ot); EmitConst(dst, true, TBool); return; }
            if (!IsRef(ot))
            {
                // a value's type is known: evaluate the operand for its effects, the answer is a constant
                Any(ie.Operand);
                EmitConst(dst, t.IsAssignableFrom(ot) != ie.Not, TBool);
                return;
            }
            int src = Any(ie.Operand);
            Emit(Op.IsInst, dst, src, PoolIndex(t));
            if (ie.Not) Emit(Op.NotB, dst, dst);
            if (ie.Decl != null)
            {
                var skip = new Label();
                EmitJump(ie.Not ? Op.JmpIf : Op.JmpIfNot, skip, dst); // (x is not T c: c is set when x is a T)
                if (IsRef(t)) Emit(Op.MovRef, ie.Decl.Slot, src);
                else Emit(Op.Unbox, ie.Decl.Slot, src, PoolIndex(ScriptTypes.Erase(t)));
                Mark(skip);
            }
        }

        /// <summary>The function of a script class's operator (on either operand's class or a base), or null.</summary>
        string? ScriptOperator(Type t, string name)
        {
            for (var k = (t as ScriptClassType)?.Class; k != null; k = k.Base)
                if (_locals.TryGetValue(Qual(k, name), out var f) && f.Func != null) return Qual(k, name);
            return null;
        }

        /// <summary>x ?? y: null ?? y, x ?? throw e, T? ?? T (a T), else the type both convert to (a reference / nullable one).</summary>
        Type BindCoalesce(BinaryExpr b, Type l, Type r)
        {
            if (l == TNull && r != TNull && !IsMarker(r)) { b.Lifted = b.Right; return b.Type = r; }
            if (b.Right is ThrowExpr && IsRef(l) && !IsMarker(l) && l != TNull)
            {
                b.OpType = l; // x ?? throw e: x's value (T? gives a T)
                return b.Type = IsNullable(l) ? NonNullable(l) : l;
            }
            if (!IsRef(l) || IsMarker(l) || r == TVoid || IsMarker(r)) throw new SlimCsException($"{Name(l)} ?? {Name(r)} は計算できません", b.Pos);
            if (IsNullable(l) && !IsNullable(r) && r != TNull && ImplicitlyConvertible(r, Nullable.GetUnderlyingType(l)!))
            {
                b.OpType = l; // T? ?? T is a T
                return b.Type = NonNullable(l);
            }
            if (l == TNull || ImplicitlyConvertible(r, l) && l != TNull) b.OpType = l == TNull ? r : l;
            else if (IsRef(r) && ImplicitlyConvertible(l, r)) b.OpType = r;
            else throw new SlimCsException($"{Name(l)} ?? {Name(r)} は計算できません", b.Pos);
            if (!IsRef(b.OpType)) throw new SlimCsException($"{Name(l)} ?? {Name(r)} は計算できません", b.Pos);
            return b.Type = b.OpType;
        }

        /// <summary>x op y with a T? operand: == / != compare the boxes; others run on the values, null when one is null (a comparison: false).</summary>
        Type BindLifted(BinaryExpr b, Type l, Type r)
        {
            if (b.Op == "==" || b.Op == "!=")
            {
                // both sides as the same T? (null, or a boxed T): equal when both are null or the values are equal
                var nt = IsNullable(l) ? l : r;
                if ((l != nt && !ImplicitlyConvertible(l, nt)) || (r != nt && !ImplicitlyConvertible(r, nt)))
                    throw new SlimCsException($"{Name(l)} {b.Op} {Name(r)} は計算できません", b.Pos);
                if (l != nt) { Undo(UndoKind.BinaryLeft, b, b.Left); b.Left = new CastExpr { Pos = b.Left.Pos, To = nt, Operand = b.Left, Type = nt }; }
                if (r != nt) { Undo(UndoKind.BinaryRight, b, b.Right); b.Right = new CastExpr { Pos = b.Right.Pos, To = nt, Operand = b.Right, Type = nt }; }
                b.OpMethod = typeof(VmHelpers).GetMethod(b.Op == "==" ? nameof(VmHelpers.BoxEquals) : nameof(VmHelpers.BoxNotEquals))!;
                return b.Type = TBool;
            }
            // x op y on the values; null when an operand is null (a comparison is then false)
            HoleExpr? hl = IsNullable(l) ? new HoleExpr { Pos = b.Left.Pos, Type = l } : null;
            HoleExpr? hr = IsNullable(r) ? new HoleExpr { Pos = b.Right.Pos, Type = r } : null;
            Expr lifted = new BinaryExpr
            {
                Pos = b.Pos, Op = b.Op,
                Left = hl != null ? new MemberExpr { Pos = b.Left.Pos, Target = hl, Name = "Value" } : b.Left,
                Right = hr != null ? new MemberExpr { Pos = b.Right.Pos, Target = hr, Name = "Value" } : b.Right,
            };
            if (hr != null) lifted = new NullCondExpr { Pos = b.Pos, Target = b.Right, Hole = hr, Access = lifted };
            if (hl != null) lifted = new NullCondExpr { Pos = b.Pos, Target = b.Left, Hole = hl, Access = lifted };
            if (IsCompare(b.Op)) lifted = new BinaryExpr { Pos = b.Pos, Op = "??", Left = lifted, Right = new LitExpr { Pos = b.Pos, Value = false, Type = TBool } };
            b.Lifted = lifted;
            return b.Type = Bind(lifted);
        }

        /// <summary>Operators on host enums (== != &amp; | ^ &lt; &gt; -, E + n), else null.</summary>
        Type? BindEnumOp(BinaryExpr b, Type l, Type r)
        {
            if (l == r && (b.Op == "==" || b.Op == "!=")) { b.OpType = KindOf(l) == Kind.I64 ? TLong : TInt; return b.Type = TBool; }
            if (l == r && (b.Op == "&" || b.Op == "|" || b.Op == "^")) { b.OpType = KindOf(l) == Kind.I64 ? TLong : TInt; return b.Type = l; }
            // the underlying type decides the comparison (a ulong enum compares unsigned)
            if (l == r && IsCompare(b.Op)) { b.OpType = UProm(Enum.GetUnderlyingType(l)); return b.Type = TBool; }
            if (l == r && b.Op == "-") { b.OpType = UProm(Enum.GetUnderlyingType(l)); return b.Type = b.OpType; }
            if ((b.Op == "+" || b.Op == "-") && l.IsEnum != r.IsEnum && !(b.Op == "-" && r.IsEnum))
            {
                // E + n, n + E, E - n: an E
                var en = l.IsEnum ? l : r; var other = l.IsEnum ? r : l; var u = UProm(Enum.GetUnderlyingType(en));
                if (IsIntegral(other) && (ImplicitlyConvertible(other, u) || ConstFits(l.IsEnum ? b.Right : b.Left, u))) { b.OpType = u; return b.Type = en; }
            }
            return null;
        }

        Type BindBinary(BinaryExpr b)
        {
            var l = Bind(b.Left);
            var r = Bind(b.Right);
            if (r == TTypeRef && b.Op == "==" && l != TTypeRef && (b.Right as NameExpr)?.M?.StaticType is Type pt)
            {
                // a pattern naming types (`x is A or B`, `A or B =>`): x is A
                b.Lowered = new IsExpr { Pos = b.Pos, Operand = b.Left, T = pt };
                Bind(b.Lowered);
                b.OpType = TBool;
                return b.Type = TBool;
            }
            if ((b.Op == "==" || b.Op == "!=") && (l == TNull) != (r == TNull) && (l == TNull ? r : l) is Type vt0 && vt0.IsValueType && !IsMarker(vt0) && vt0 != TVoid && Nullable.GetUnderlyingType(ScriptTypes.Erase(vt0)) == null && !(vt0 is ScriptClassType)
                && (l == TNull ? b.Right : b.Left) is NameExpr or HoleExpr or MemberExpr)
            {
                // a (non-nullable) value compared with null: never null (a positional pattern's x != null of a plain tuple)
                b.Lowered = new LitExpr { Pos = b.Pos, Value = b.Op == "!=", Type = TBool };
                Bind(b.Lowered);
                b.OpType = TBool;
                return b.Type = TBool;
            }
            if ((b.Op == "==" || b.Op == "!=") && l == typeof(object) && b.Right is LitExpr { Value: { } cv } && r.IsValueType && (b.Left is NameExpr || b.Left is HoleExpr || b.Left is MemberExpr))
            {
                // o is 0 / o is false (o an object): o is int && (int)o == 0
                var test = new BinaryExpr { Pos = b.Pos, Op = "&&", Left = new IsExpr { Pos = b.Pos, Operand = b.Left, T = r }, Right = new BinaryExpr { Pos = b.Pos, Op = "==", Left = new CastExpr { Pos = b.Pos, To = r, Operand = b.Left }, Right = b.Right } };
                b.Lowered = b.Op == "==" ? test : new UnaryExpr { Pos = b.Pos, Op = "!", Operand = test };
                Bind(b.Lowered);
                b.OpType = TBool;
                return b.Type = TBool;
            }
            if (l == TVoid || r == TVoid) throw new SlimCsException("値のない式です", b.Pos);
            if ((b.Op == "+" || b.Op == "-") && typeof(Delegate).IsAssignableFrom(l) && (r == l || r == TNull))
            {
                // d + e / d - e (an event's += / -=): Delegate.Combine / Remove, the same delegate type
                b.OpMethod = typeof(Delegate).GetMethod(b.Op == "+" ? "Combine" : "Remove", new[] { typeof(Delegate), typeof(Delegate) });
                return b.Type = l;
            }
            if ((l is ScriptClassType || r is ScriptClassType) && Parser.OperatorName(b.Op, 2) is string opn && (ScriptOperator(l, opn) ?? ScriptOperator(r, opn)) is string opf)
            {
                b.ScriptOp = new CallExpr { Pos = b.Pos, Callee = new NameExpr { Pos = b.Pos, Name = opf } };
                b.ScriptOp.Args.Add(b.Left); b.ScriptOp.Args.Add(b.Right);
                return b.Type = Bind(b.ScriptOp);
            }
            if (b.Op == "??") return BindCoalesce(b, l, r);
            if ((IsNullable(l) || IsNullable(r)) && l != TNull && r != TNull && b.Op != "&&" && b.Op != "||") return BindLifted(b, l, r);
            if (b.Op != "&&" && b.Op != "||" && (IsStruct(l) || IsStruct(r) || (IsRef(l) && l != TString && l != TNull) || (IsRef(r) && r != TString && r != TNull)))
            {
                if (FindOperator(b.Op, b.Left, b.Right) is System.Reflection.MethodInfo op) { b.OpMethod = op; return b.Type = op.ReturnType; }
                if ((b.Op == "==" || b.Op == "!=") && IsRef(l) && IsRef(r) && !IsBoxedStruct(l) && !IsBoxedStruct(r)) { b.OpType = typeof(object); return b.Type = TBool; }
                if ((b.Op == "==" || b.Op == "!=") && l == r && (IsStruct(l) || IsBoxedStruct(l)))
                {
                    b.OpMethod = typeof(VmHelpers).GetMethod(b.Op == "==" ? nameof(VmHelpers.BoxEquals) : nameof(VmHelpers.BoxNotEquals))!;
                    return b.Type = TBool;
                }
            }
            if ((l.IsEnum || r.IsEnum) && BindEnumOp(b, l, r) is Type et) return et;
            switch (b.Op)
            {
                case "+" when l == TString || r == TString:
                    b.OpType = TString;
                    return b.Type = TString;
                case "+":
                case "-":
                case "*":
                case "/":
                case "%":
                    if (!IsNumeric(l) || !IsNumeric(r) || !(Promote(b, l, r) is Type pa)) break;
                    b.OpType = pa;
                    return b.Type = b.OpType;
                case "&":
                case "|":
                case "^":
                    if (l == TBool && r == TBool) { b.OpType = TBool; return b.Type = TBool; }
                    if (!IsIntegral(l) || !IsIntegral(r) || !(Promote(b, l, r) is Type pb)) break;
                    b.OpType = pb;
                    return b.Type = b.OpType;
                case "<<":
                case ">>":
                    if (!IsIntegral(l) || !IsIntegral(r) || (Num(r) > 6 && !ConstFits(b.Right, TInt))) break;
                    b.OpType = UProm(l);
                    return b.Type = b.OpType;
                case "<":
                case ">":
                case "<=":
                case ">=":
                    if (!IsNumeric(l) || !IsNumeric(r) || !(Promote(b, l, r) is Type pc)) break;
                    b.OpType = pc;
                    return b.Type = TBool;
                case "==":
                case "!=":
                    if (IsNumeric(l) && IsNumeric(r)) { if (!(Promote(b, l, r) is Type pe)) break; b.OpType = pe; }
                    else if (l == TBool && r == TBool) b.OpType = TInt;
                    else if ((l == TString || l == TNull) && (r == TString || r == TNull)) b.OpType = TString;
                    else break;
                    return b.Type = TBool;
                case "&&":
                case "||":
                    if (l != TBool || r != TBool) break;
                    b.OpType = TBool;
                    return b.Type = TBool;
            }
            throw new SlimCsException($"{Name(l)} {b.Op} {Name(r)} は計算できません", b.Pos);
        }

        // ---- expressions ----

        /// <summary>Returns a slot holding the value of e (a local's own slot when possible).</summary>
        int Any(Expr e)
        {
            Bind(e);
            if (e is NameExpr n)
            {
                if (n.Via != null) return Any(n.Via); // a host member read by its bare name (a class with a host base)
                NoteRead(n);
                return n.Local!.Slot;
            }
            if (e is HoleExpr hole) return hole.Slot;
            if (e is MemberExpr me) return AnyMember(me);
            if (e is LitExpr lit && lit.Value != null && !IsRef(e.Type!) && !IsStruct(e.Type!)) return ConstSlot(lit.Value);
            int t = Temp(e.Type!);
            Into(e, t);
            return t;
        }

        /// <summary>Returns a slot holding e converted to type t.</summary>
        /// <summary>A numeric conversion that is a plain Mov4 of the slot (EmitNumConvert): byte / ushort / char / int bits widening.</summary>
        static bool NumConvIsMove(Type from, Type to)
        {
            int nf = Num(Under(from)), nt = Num(Under(to));
            if (nf == 0 || nt == 0 || nf > 7 || nt > 7 || nf == 1 || nf == 3) return nf == nt && nf > 0 && nf <= 7;
            if (nt == 1 || nt == 3 || nt == 6 || nt == 7) return true;
            return nf <= 5 && nf <= nt && !(nf == 5 && nt == 4) && !(nf == 4 && nt == 5);
        }

        /// <summary>int locals read as long in a for loop's condition / step that nothing in the loop writes: their long value, made before the loop.</summary>
        Dictionary<Local, int>? _widen;

        void WidenInvariants(ForStmt f)
        {
            if (f.Cond == null) return;
            // only a loop whose condition / step reads a .Length or computes in long has anything to hoist (skip walking its body)
            Bind(f.Cond);
            bool candidate = false;
            void Pre(object n) => Walk(n, x => { if (x is MemberExpr { Name: "Length" } || x is BinaryExpr { OpType: var ot } && ot == TLong) candidate = true; });
            Pre(f.Cond); foreach (var it in f.Iter) { Bind(it); Pre(it); }
            if (!candidate) return;
            var written = new HashSet<string>();
            bool opaque = false;
            void Scan(object n) => Walk(n, x =>
            {
                switch (x)
                {
                    case AssignExpr { Target: NameExpr an }: written.Add(an.Name); break;
                    case UnaryExpr { Op: "++" or "--", Operand: NameExpr un }: written.Add(un.Name); break;
                    case RefArgExpr: case CallExpr: case LambdaExpr: case FuncDeclStmt: case TryStmt: opaque = true; break; // a call may run a lambda that writes it
                }
            });
            Scan(f.Cond); Scan(f.Body); foreach (var it in f.Iter) Scan(it);
            if (opaque) return;
            // s.Length / a.Length of a string / array local the loop does not write: read once before the loop
            Bind(f.Cond);
            bool hoisted = false;
            Walk(f.Cond, x =>
            {
                if (!(x is BinaryExpr { OpMethod: null, Lifted: null } b) || !IsCompare(b.Op)) return;
                Expr? H(Expr o)
                {
                    if (!(o is MemberExpr { Name: "Length", Target: NameExpr { Local: { } l } tn } me) || written.Contains(tn.Name) || l.LamDepth != _lamDepth) return null;
                    if (!(l.Type == TString || l.Type.IsArray && l.Type.GetArrayRank() == 1) || Bind(me) != TInt) return null;
                    var h = Declare("$len" + _hidden++, TInt, f.Pos);
                    Into(me, h.Slot);
                    hoisted = true;
                    var ne = new NameExpr { Pos = me.Pos, Name = h.Name };
                    Bind(ne);
                    return ne;
                }
                if (H(b.Left) is { } nl) { Undo(UndoKind.BinaryLeft, b, b.Left); b.Left = nl; }
                if (H(b.Right) is { } nr) { Undo(UndoKind.BinaryRight, b, b.Right); b.Right = nr; }
            });
            if (hoisted) EndStatement();
            var found = new List<Local>();
            void Find(object n) => Walk(n, x =>
            {
                if (x is BinaryExpr { OpMethod: null, Lifted: null } b && b.OpType == TLong)
                    foreach (var o in new[] { b.Left, b.Right })
                        if (o is NameExpr { Local: { } l } on && l.Type == TInt && !l.ReadOnly && l.LamDepth == _lamDepth && !written.Contains(on.Name) && !found.Contains(l)) found.Add(l);
            });
            Bind(f.Cond); Find(f.Cond);
            foreach (var it in f.Iter) { Bind(it); Find(it); }
            if (found.Count == 0) return;
            _widen = _widen == null ? new Dictionary<Local, int>() : new Dictionary<Local, int>(_widen);
            foreach (var l in found)
            {
                var w = Declare("$w" + _hidden++, TLong, f.Pos);
                EmitConvert(w.Slot, l.Slot, TInt, TLong);
                _widen[l] = w.Slot;
            }
            EndStatement();
        }

        int AnyAs(Expr e, Type t)
        {
            var et = Bind(e);
            if (t == TLong && _widen != null && e is NameExpr { Local: { } wl } && _widen.TryGetValue(wl, out int ws)) return ws;
            if (et == t || NumConvIsMove(et, t)) return Any(e);
            if (e is LitExpr lit && lit.Value != null && IsNumeric(et) && IsNumeric(t)) return ConstSlot(ConvertConst(lit.Value, t));
            int tmp = Temp(t);
            IntoAs(e, tmp, t);
            return tmp;
        }

        void IntoAs(Expr e, int dst, Type t)
        {
            var et = Bind(e);
            if (et == TInt && (t == TString || t == typeof(object)) && EnumOf(e) != null && (t == TString || t == typeof(object))) { EmitEnumName(e, dst); return; } // a script enum as a string / object: its name
            if (t == TLong && _widen != null && e is NameExpr { Local: { } wl } && _widen.TryGetValue(wl, out int ws)) { EmitMove(dst, ws, TLong); return; }
            if (et == t || NumConvIsMove(et, t)) { Into(e, dst); return; }
            if (t == typeof(ReadOnlyMemory<char>) && (e is SpanExpr || et == TString || et == typeof(char[])))
            {
                // a ReadOnlySpan<char> (a ReadOnlyMemory<char>) over a string, a char array or a span of one: the same memory
                var mem = new CallExpr { Pos = e.Pos, Callee = new MemberExpr { Pos = e.Pos, Target = new NameExpr { Pos = e.Pos, Name = "SlimCs.ScriptRanges" }, Name = "Mem" } };
                if (e is SpanExpr se) { mem.Args.Add(se.Arr); mem.Args.Add(se.Off); mem.Args.Add(se.Len ?? new LitExpr { Pos = e.Pos, Value = -1, Type = TInt }); }
                else mem.Args.Add(e);
                Into(mem, dst);
                return;
            }
            if (e is TupleExpr te && ScriptTypes.IsTuple(t) && et.IsGenericType && t.GetGenericArguments().Length == te.Elems.Count)
            {
                // (5, 6) as a (long, int): a tuple of the elements converted (not the int pair's bytes)
                var ta = t.GetGenericArguments();
                var conv = new TupleExpr { Pos = te.Pos };
                for (int i = 0; i < ta.Length; i++) conv.Elems.Add(Bind(te.Elems[i]) == ta[i] ? te.Elems[i] : new CastExpr { Pos = te.Elems[i].Pos, To = ta[i], Operand = te.Elems[i] });
                if (ScriptGenericType.Untagged(Bind(conv)) == ScriptGenericType.Untagged(t)) { Into(conv, dst); return; }
            }
            if (e is LitExpr lit && lit.Value != null && IsNumeric(et) && IsNumeric(t))
            {
                EmitConst(dst, ConvertConst(lit.Value, t), t);
                return;
            }
            int src = Any(e);
            EmitConvert(dst, src, et, t);
        }

        /// <summary>Evaluates e into dst. dst &lt; 0 discards the value (only for side-effect expressions).</summary>
        // pairs (end code offset, source position): an error in the instructions up to the offset (after the previous pair's) is reported there
        readonly List<int> _posMap = new List<int>();

        void MarkPos(int pos)
        {
            int n = _posMap.Count;
            if (n > 0 && _posMap[n - 2] == _code.Count) return; // no instruction since the last mark
            _posMap.Add(_code.Count); _posMap.Add(pos);
        }

        /// <summary>
        /// `x = v` / `x op= v` into the box x already holds (Recycle; no closure: an assignment allocates nothing here).
        /// </summary>
        bool RecycleAssign(AssignExpr a, Local rl, Type lt)
        {
            if (!CanRecycle(rl, a.Compound ?? a.Value, out int sr)) return false;
            int t = Temp(rl.Type);
            int saved = _recycle;
            _recycle = sr;
            try
            {
                if (a.Compound == null) IntoAs(a.Value, t, lt);
                else if (a.Compound.Type == lt) Binary(a.Compound, t);
                else { int c2 = Temp(a.Compound.Type!); Binary(a.Compound, c2); CompoundConvert(a.Compound, t, c2, lt); }
            }
            finally { _recycle = saved; }
            RecycleSwap(rl, sr, t);
            return true;
        }

        void Into(Expr e, int dst)
        {
            IntoCore(e, dst);
            // the instructions of e itself come after those of its operands: they are what is left since the last mark
            if (!(e is LitExpr || e is NameExpr || e is HoleExpr || e is LambdaExpr || e is CondExpr)) MarkPos(e is IndexExpr ix && ix.Args.Count > 0 ? ix.Args[0].Pos : e.Pos);
        }

        // (the big kinds emit in methods of their own: IntoCore's frame stays small, docs/PERF_NOTES.md)
        void IntoCore(Expr e, int dst)
        {
            EnoughStack(e.Pos);
            var type = Bind(e);
            switch (e)
            {
                case LitExpr lit:
                    if (dst >= 0) EmitConst(dst, lit.Value, type);
                    return;
                case NameExpr { Via: { } via }:
                    Into(via, dst);
                    return;
                case NameExpr n:
                    NoteRead(n);
                    if (dst >= 0) EmitMove(dst, n.Local!.Slot, type);
                    return;
                case MemberExpr me:
                    IntoMember(me, dst);
                    return;
                case SpanExpr se:
                    Into(se.Materialize(), dst);
                    return;
                case StructCopyExpr sce:
                    IntoOfStructCopyExpr(sce, dst, type, e);
                    return;
                case TupleExpr tu:
                    Into(tu.New!, dst);
                    return;
                case SpanArgExpr sa:
                    Into(sa._call ??= SpanArgCall(sa), dst); // (16 bytes into the span's slot)
                    return;
                case ThrowExpr te:
                    IntoOfThrowExpr(te, dst, type, e);
                    return;
                case SpanCheckExpr sc:
                    IntoOfSpanCheckExpr(sc, dst, type, e);
                    return;
                case SpanIndexExpr si:
                    IntoOfSpanIndexExpr(si, dst, type, e);
                    return;
                case CallExpr aw when IsAwait(aw):
                    IntoAwait(aw, dst);
                    return;
                case CallExpr { EnumStr: true, Callee: MemberExpr esm }:
                    if (dst >= 0) EmitEnumName(esm.Target, dst); else Into(esm.Target, -1);
                    return;
                case CallExpr call when call.Branches != null:
                    EmitVirtualCall(call, dst);
                    return;
                case CallExpr call:
                    IntoOfCallExpr(call, dst, type, e);
                    return;
                case NewExpr ne:
                    IntoNew(ne, dst);
                    return;
                case IndexExpr ix:
                    IntoIndex(ix, dst);
                    return;
                case NewArrayExpr na:
                    IntoNewArray(na, dst);
                    return;
                case LambdaExpr lam:
                    IntoLambda(lam, dst);
                    return;
                case UnaryExpr u:
                    Unary(u, dst);
                    return;
                case BinaryExpr b:
                    Binary(b, dst);
                    return;
                case AssignExpr a:
                    IntoOfAssignExpr(a, dst, type, e);
                    return;
                case SwitchExpr se:
                    IntoOfSwitchExpr(se, dst, type, e);
                    return;
                case CondExpr c:
                    IntoOfCondExpr(c, dst, type, e);
                    return;
                case CastExpr ce:
                    IntoOfCastExpr(ce, dst, type, e);
                    return;
                case CheckedExpr ck:
                {
                    bool was = _checked; _checked = ck.On;
                    try { Into(ck.Operand, dst); } finally { _checked = was; }
                    return;
                }
                case IsExpr ie:
                    IntoIs(ie, dst);
                    return;
                case TypeExpr te:
                    IntoOfTypeExpr(te, dst, type, e);
                    return;
                case HoleExpr h:
                    if (dst >= 0) EmitMove(dst, h.Slot, type);
                    return;
                case NullCondExpr nc:
                    IntoOfNullCondExpr(nc, dst, type, e);
                    return;
            }
            throw new InvalidOperationException(e.GetType().Name);
        }

        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        void IntoOfStructCopyExpr(StructCopyExpr sce, int dst, Type type, Expr e)
        {
            if (dst < 0) dst = Temp(sce.Type!);
            if (sce.New != null) EmitNewStruct(dst, sce.New.Class);
            else Emit(Op.CloneS, dst, Any(sce.Operand!));
            return;
        }

        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        void IntoOfThrowExpr(ThrowExpr te, int dst, Type type, Expr e)
        {
            EmitThrow(te.Value, te.Pos);
        }

        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        void IntoOfSpanCheckExpr(SpanCheckExpr sc, int dst, Type type, Expr e)
        {
            int a = AnyAs(sc.Start, TInt), l = AnyAs(sc.Len, TInt), n = AnyAs(sc.N, TInt);
            Emit(Op.SpanChk, dst, a, l);
            Emit(n);
            return;
        }

        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        void IntoOfSpanIndexExpr(SpanIndexExpr si, int dst, Type type, Expr e)
        {
            // SpanIx dst i off len: dst = off + i after (uint)i < (uint)len
            int i = AnyAs(si.Index, TInt), o = AnyAs(si.Off, TInt), n = AnyAs(si.Len, TInt);
            Emit(Op.SpanIx, dst, i, o);
            Emit(n);
            return;
        }

        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        void IntoOfCallExpr(CallExpr call, int dst, Type type, Expr e)
        {
            if (call.Func == null && call.Method?.DeclaringType == typeof(System.Linq.Enumerable) && TryLinqLoop(call, dst)) return;
            if (call.Before != null) foreach (var b in call.Before) Into(b, -1);
            if (call.After != null && dst >= 0 && call.Type != TVoid)
            {
                // the result goes through a temp: the copies back may write the variable dst is
                int res = Temp(call.Type!);
                if (call.Func != null && SlimBindings.UseDirectLambdaCalls) EmitFuncCall(call, res); else EmitCall(call.Method!, call.Receiver, call.Args, res);
                foreach (var a in call.After) Into(a, -1);
                EmitMove(dst, res, call.Type!);
                return;
            }
            if (call.Func != null && SlimBindings.UseDirectLambdaCalls) EmitFuncCall(call, dst);
            else EmitCall(call.Method!, call.Receiver, call.Args, call.Type == TVoid ? -1 : dst);
            if (call.After != null) foreach (var a in call.After) Into(a, -1);
            return;
        }

        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        void IntoOfAssignExpr(AssignExpr a, int dst, Type type, Expr e)
        {
            int slot;
            if (a.ScriptSet != null) { Into(a.ScriptSet, -1); if (dst >= 0 && a.Target is IndexExpr six) Into(six.ScriptGet!, dst); return; }
            if (a.Target is IndexExpr tix) { AssignIndex(a, tix, dst); return; }
            if (a.Target is NameExpr tn) slot = tn.Local!.Slot;
            else if (!TryPlace(a.Target, out slot)) { AssignMember(a, (MemberExpr)a.Target, dst); return; }
            var lt = a.Target.Type!;
            if (dst < 0 && a.Target is NameExpr { Local: { } rl } && RecycleAssign(a, rl, lt)) return;
            if (a.Compound == null) IntoAs(a.Value, slot, lt);
            else
            {
                var bt = a.Compound.Type!;
                if (bt == lt) Binary(a.Compound, slot);
                else
                {
                    int tmp = Temp(bt);
                    Binary(a.Compound, tmp);
                    CompoundConvert(a.Compound, slot, tmp, lt);
                }
            }
            if (dst >= 0) EmitMove(dst, slot, type);
            return;
        }

        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        void IntoOfSwitchExpr(SwitchExpr se, int dst, Type type, Expr e)
        {
            se.Hole.Slot = Any(se.Subject);
            if (dst < 0 && type != TVoid) dst = Temp(type);
            var end = new Label();
            for (int i = 0; i < se.Arms.Count; i++)
            {
                var (test, guard, value, _, _, _) = se.Arms[i];
                var next = new Label();
                if (test != null) Jump(test, false, next);
                if (se.ArmLocals![i] is Local al)
                {
                    if (se.ArmCasts?[i] is CastExpr ac) { al.Slot = Temp(ac.To); IntoAs(ac, al.Slot, ac.To); } // a value-type variable: its own slot
                    else al.Slot = se.Hole.Slot;
                }
                if (guard != null) Jump(guard, false, next);
                if (value is ThrowExpr) Into(value, -1); else IntoAs(value, dst, type);
                EmitJump(Op.Jmp, end);
                Mark(next);
            }
            Mark(end);
            return;
        }

        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        void IntoOfCondExpr(CondExpr c, int dst, Type type, Expr e)
        {
            if (dst < 0) dst = Temp(type);
            var els = new Label();
            var end = new Label();
            Jump(c.Cond, false, els);
            if (c.Then is ThrowExpr) Into(c.Then, -1); else IntoAs(c.Then, dst, type);
            EmitJump(Op.Jmp, end);
            Mark(els);
            if (c.Else is ThrowExpr) Into(c.Else, -1); else IntoAs(c.Else, dst, type);
            Mark(end);
            return;
        }

        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        void IntoOfCastExpr(CastExpr ce, int dst, Type type, Expr e)
        {
            if (dst < 0) dst = Temp(type);
            var from = ce.Operand.Type!;
            if (ce.To is ScriptClassType && IsRef(ce.To) && IsRef(from) && from != TNull && !ce.To.IsAssignableFrom(from)) // (a value struct: unboxed below)
            {
                // to a script class: its objects are ScriptObjects (which class: not checked)
                if (typeof(ScriptObject).IsAssignableFrom(from) || from is ScriptClassType) EmitMove(dst, Any(ce.Operand), ce.To);
                else Emit(Op.CastRef, dst, Any(ce.Operand), PoolIndex(typeof(ScriptObject)));
                return;
            }
            if (from is ScriptClassType rfc && !(ce.To is ScriptClassType) && ce.To != typeof(object) && rfc.Class.RelayFor(ce.To) != null) { IntoAs(ce.Operand, dst, ce.To); return; } // its relay
            if (IsRef(from) && from != TNull && UserConversion(from, ce.To, true) == null)
            {
                if (!IsRef(ce.To)) { Emit(Op.Unbox, dst, Any(ce.Operand), PoolIndex(ScriptTypes.Erase(ce.To))); return; }
                if (!ce.To.IsAssignableFrom(from)) { Emit(Op.CastRef, dst, Any(ce.Operand), PoolIndex(ce.To)); return; }
            }
            if (ce.Checked && ChkConvCode(Under(from), Under(ce.To)) is int code && code >= 0) { Emit(Op.ChkConv, dst, AnyAs(ce.Operand, from), code); return; }
            IntoAs(ce.Operand, dst, ce.To);
            return;
        }

        /// <summary>A compound assignment's result (computed as int / long ...) back to the variable's type: checked like C# when cb is.</summary>
        void CompoundConvert(BinaryExpr cb, int dst, int src, Type to)
        {
            var from = cb.Type!;
            if (cb.Checked && ChkConvCode(Under(from), Under(to)) is int code && code >= 0) Emit(Op.ChkConv, dst, src, code);
            else EmitConvert(dst, src, from, to);
        }

        /// <summary>Op.ChkConv's code for a numeric conversion that may overflow (to an integer type; not implicit), else -1.</summary>
        static int ChkConvCode(Type from, Type to)
        {
            var f = Type.GetTypeCode(from); var t = Type.GetTypeCode(to);
            bool num(TypeCode c) => c >= TypeCode.Char && c <= TypeCode.Double;
            if (!from.IsPrimitive || !to.IsPrimitive || !num(f) || !num(t) || f == t || t == TypeCode.Single || t == TypeCode.Double || StdImplicit(from, to)) return -1;
            return (int)f * 32 + (int)t;
        }

        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        void IntoOfTypeExpr(TypeExpr te, int dst, Type type, Expr e)
        {
            if (dst < 0) return;
            if (!te.Default) EmitConst(dst, te.T, type);
            else if (type is ScriptClassType { Class: { Value: { } } }) Emit(Op.ZeroBytes, dst, SlotBytes(type)); // a value struct: zero bytes
            else EmitConst(dst, ConvertConstDefault(type), type);
            return;
        }

        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        void IntoOfNullCondExpr(NullCondExpr nc, int dst, Type type, Expr e)
        {
            nc.Hole.Slot = Any(nc.Target);
            var nul = new Label();
            EmitJump(Op.JmpNull, nul, nc.Hole.Slot);
            if (type == TVoid)
            {
                if (nc.Access.Type == TVoid) Into(nc.Access, -1); else Any(nc.Access);
                Mark(nul);
                return;
            }
            if (dst < 0) dst = Temp(type);
            var end = new Label();
            IntoAs(nc.Access, dst, type);
            EmitJump(Op.Jmp, end);
            Mark(nul);
            EmitConst(dst, null, type);
            Mark(end);
            return;
        }

        void Unary(UnaryExpr u, int dst)
        {
            var t = u.Type!;
            if (u.Op == "++" || u.Op == "--")
            {
                if (u.Compound != null)
                {
                    if (u.Postfix && dst >= 0) { Into(u.Operand, dst); Into(u.Compound, -1); }
                    else Into(u.Compound, dst);
                    return;
                }
                if (u.Operand is IndexExpr uix) { IncrementIndex(u, uix, dst); return; }
                TryPlace(u.Operand, out int place);
                int delta = u.Op == "++" ? 1 : -1;
                if (u.Postfix && dst >= 0) EmitMove(dst, place, t);
                Increment(place, t, delta, u.Checked);
                if (!u.Postfix && dst >= 0) EmitMove(dst, place, t);
                return;
            }
            if (dst < 0) dst = Temp(t);
            if (u.OpMethod != null) { EmitCall(u.OpMethod, null, new[] { u.Operand }, dst); return; }
            switch (u.Op)
            {
                case "+": IntoAs(u.Operand, dst, t); return;
                case "!": Emit(Op.NotB, dst, Any(u.Operand)); return;
                case "-":
                {
                    int s = AnyAs(u.Operand, t);
                    if (u.Checked && (t == TInt || t == TLong)) { Emit(t == TInt ? Op.ChkNegI32 : Op.ChkNegI64, dst, s); return; }
                    Emit(KindOf(t) switch { Kind.I32 => Op.NegI32, Kind.I64 => Op.NegI64, Kind.F32 => Op.NegF32, _ => Op.NegF64 }, dst, s);
                    return;
                }
                case "~":
                {
                    int s = AnyAs(u.Operand, t);
                    Emit(KindOf(t) == Kind.I64 ? Op.NotI64 : Op.NotI32, dst, s);
                    return;
                }
            }
        }

        void Increment(int slot, Type t, int delta, bool chk = false)
        {
            if (chk && ChkOp("+", t) >= 0) { Emit(ChkOp(delta > 0 ? "+" : "-", t), slot, slot, ConstSlot(ConvertConst(1, t))); return; }
            if (chk && ChkConvCode(TInt, Under(t)) is int cc && cc >= 0) { Emit(Op.AddI32Imm, slot, slot, delta); Emit(Op.ChkConv, slot, slot, cc); return; } // byte / short / char: back in range or OverflowException
            int nt = Num(t);
            if (nt <= 6)
            {
                if (delta == 1) { _lastInc = t == TInt ? _code.Count : -1; Emit(Op.IncI32, slot); }
                else Emit(Op.AddI32Imm, slot, slot, delta);
                // byte / ushort / char stay zero-extended (sbyte / short: only the low bits count)
                if (nt == 2) Emit(Op.AndI32Imm, slot, slot, 255);
                else if (nt == 4 || nt == 5) Emit(Op.ToChar, slot, slot);
                return;
            }
            int one = ConstSlot(ConvertConst(delta, t));
            Emit(ArithOp("+", KindOf(t)), slot, slot, one);
        }

        static int ArithOp(string op, Kind k)
        {
            int baseOp = op switch
            {
                "+" => Op.AddI32,
                "-" => Op.SubI32,
                "*" => Op.MulI32,
                "/" => Op.DivI32,
                "%" => Op.RemI32,
                "<" => Op.LtI32,
                "<=" => Op.LeI32,
                ">" => Op.GtI32,
                ">=" => Op.GeI32,
                "==" => Op.EqI32,
                "!=" => Op.NeI32,
                _ => -1,
            };
            if (baseOp >= 0)
            {
                // per-kind blocks: Add Sub Mul Div Rem Neg Lt Le Gt Ge Eq Ne (12 ops each)
                const int stride = Op.AddI64 - Op.AddI32;
                return baseOp + stride * (int)k;
            }
            int ib = op switch { "&" => Op.AndI32, "|" => Op.OrI32, "^" => Op.XorI32, "<<" => Op.ShlI32, ">>" => Op.ShrI32, _ => throw new InvalidOperationException(op) };
            if (k == Kind.I32) return ib;
            if (k == Kind.I64) return ib + (Op.AndI64 - Op.AndI32);
            throw new InvalidOperationException(op);
        }

        /// <summary>The `checked` instruction for + - * on int / uint / long / ulong (-1: none, the plain one).</summary>
        static int ChkOp(string op, Type t)
        {
            int k = t == TInt ? 0 : t == TLong ? 1 : t == TUInt ? 2 : t == TULong ? 3 : -1;
            int o = op == "+" ? 0 : op == "-" ? 1 : op == "*" ? 2 : -1;
            if (k < 0 || o < 0) return -1;
            return new[] { Op.ChkAddI32, Op.ChkSubI32, Op.ChkMulI32, Op.ChkAddI64, Op.ChkSubI64, Op.ChkMulI64, Op.ChkAddU32, Op.ChkSubU32, Op.ChkMulU32, Op.ChkAddU64, Op.ChkSubU64, Op.ChkMulU64 }[k * 3 + o];
        }
        bool _checked; // binding inside checked(...) / checked { } (CheckedExpr / CheckedStmt): the nodes get Checked

        static bool IsIntConst(Expr e, out int v)
        {
            if (e is LitExpr { Value: int i }) { v = i; return true; }
            v = 0;
            return false;
        }

        void Binary(BinaryExpr b, int dst)
        {
            if (b.ScriptOp != null) { Into(b.ScriptOp, dst); return; }
            if (b.Lowered != null) { Into(b.Lowered, dst); return; }
            var t = b.Type!;
            if (b.Lifted != null) { Into(b.Lifted, dst); return; }
            if (dst < 0) dst = Temp(t);
            var ot = b.OpType;
            if (b.Op == "??") { Coalesce(b, dst, t, ot); return; }
            if (b.OpMethod != null) { EmitCall(b.OpMethod, null, new[] { b.Left, b.Right }, dst); return; }
            if (b.Checked && ChkOp(b.Op, ot) is int chk && chk >= 0) { int cl = AnyAs(b.Left, ot), cr = AnyAs(b.Right, ot); Emit(chk, dst, cl, cr); return; }
            if (ot == typeof(object) && (b.Op == "==" || b.Op == "!=")) { Emit(b.Op == "==" ? Op.RefEq : Op.RefNe, dst, Any(b.Left), Any(b.Right)); return; }
            switch (b.Op)
            {
                case "&&":
                case "||":
                    Logic(b, dst);
                    return;
                case "<<":
                case ">>":
                {
                    if (ot == TInt && IsIntConst(b.Right, out int sh))
                    {
                        Emit(b.Op == "<<" ? Op.ShlI32Imm : Op.ShrI32Imm, dst, AnyAs(b.Left, ot), sh);
                        return;
                    }
                    int l = AnyAs(b.Left, ot), r = AnyAs(b.Right, TInt);
                    if (b.Op == ">>" && (ot == TUInt || ot == TULong)) Emit(ot == TUInt ? Op.ShrU32 : Op.ShrU64, dst, l, r);
                    else Emit(ArithOp(b.Op, KindOf(ot)), dst, l, r);
                    return;
                }
            }
            if (ot == TString)
            {
                int l = AnyAs(b.Left, TString), r = AnyAs(b.Right, TString);
                Emit(b.Op == "+" ? Op.Concat : b.Op == "==" ? Op.StrEq : Op.StrNe, dst, l, r);
                return;
            }
            if ((ot == TFloat || ot == TDouble) && (b.Op == "+" || b.Op == "-") && FusedFloat(b, dst, ot)) return;
            if (b.Op == "+" && (ot == TInt || ot == typeof(uint)) && FusedInt(b, dst, ot)) return;
            var k = KindOf(ot);
            if (k == Kind.I32 && (b.Op == "+" || b.Op == "-"))
            {
                if (IsIntConst(b.Right, out int imm) && ot == TInt)
                {
                    Emit(Op.AddI32Imm, dst, AnyAs(b.Left, ot), b.Op == "+" ? imm : unchecked(-imm));
                    return;
                }
                if (b.Op == "+" && IsIntConst(b.Left, out imm) && ot == TInt)
                {
                    Emit(Op.AddI32Imm, dst, AnyAs(b.Right, ot), imm);
                    return;
                }
            }
            if (ot == TInt)
            {
                int immOp = b.Op switch { "*" => Op.MulI32Imm, "&" => Op.AndI32Imm, "|" => Op.OrI32Imm, "^" => Op.XorI32Imm, _ => -1 };
                if (immOp >= 0)
                {
                    if (IsIntConst(b.Right, out int imm)) { Emit(immOp, dst, AnyAs(b.Left, ot), imm); return; }
                    if (IsIntConst(b.Left, out imm)) { Emit(immOp, dst, AnyAs(b.Right, ot), imm); return; }
                }
            }
            {
                int l = AnyAs(b.Left, ot), r = AnyAs(b.Right, ot);
                if (ot == TUInt || ot == TULong)
                {
                    // the operations whose result differs from the signed one
                    bool w = ot == TULong;
                    switch (b.Op)
                    {
                        case "/": Emit(w ? Op.DivU64 : Op.DivU32, dst, l, r); return;
                        case "%": Emit(w ? Op.RemU64 : Op.RemU32, dst, l, r); return;
                        case "<": Emit(w ? Op.LtU64 : Op.LtU32, dst, l, r); return;
                        case "<=": Emit(w ? Op.LeU64 : Op.LeU32, dst, l, r); return;
                        case ">": Emit(w ? Op.LtU64 : Op.LtU32, dst, r, l); return;
                        case ">=": Emit(w ? Op.LeU64 : Op.LeU32, dst, r, l); return;
                    }
                }
                Emit(ArithOp(b.Op, k), dst, l, r);
            }
        }

        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        void Coalesce(BinaryExpr b, int dst, Type t, Type ot)
        {
            // the left value goes through a temp: dst may be a variable the right side reads
            var rhs = new Label();
            var end = new Label();
            int l = AnyAs(b.Left, ot);
            EmitJump(Op.JmpNull, rhs, l);
            if (b.Right is ThrowExpr) { EmitConvert(dst, l, ot, t); EmitJump(Op.Jmp, end); Mark(rhs); Into(b.Right, -1); Mark(end); return; }
            if (ot != t) { EmitConvert(dst, l, ot, t); EmitJump(Op.Jmp, end); Mark(rhs); IntoAs(b.Right, dst, t); Mark(end); return; }
            EmitMove(dst, l, ot);
            EmitJump(Op.Jmp, end);
            Mark(rhs);
            IntoAs(b.Right, dst, ot);
            Mark(end);
            return;
        }

        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        void Logic(BinaryExpr b, int dst)
        {
            var f = new Label();
            var end = new Label();
            Jump(b, false, f);
            EmitConst(dst, true, TBool);
            EmitJump(Op.Jmp, end);
            Mark(f);
            EmitConst(dst, false, TBool);
            Mark(end);
            return;
        }

        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        bool FusedFloat(BinaryExpr b, int dst, Type ot)
        {
            // a*b + c, c + a*b, a*b - c, c - a*b: one op (no FMA: same rounding as Mul then Add)
            bool f = ot == TFloat;
            if (IsPlainMul(b.Left, ot, out var m))
            {
                int ma = AnyAs(m.Left, ot), mb = AnyAs(m.Right, ot), c = AnyAs(b.Right, ot);
                Emit(b.Op == "+" ? (f ? Op.MulAddF32 : Op.MulAddF64) : (f ? Op.MulSubF32 : Op.MulSubF64), dst, ma, mb, c);
                return true;
            }
            if (IsPlainMul(b.Right, ot, out m))
            {
                int c = AnyAs(b.Left, ot), ma = AnyAs(m.Left, ot), mb = AnyAs(m.Right, ot);
                Emit(b.Op == "+" ? (f ? Op.MulAddF32 : Op.MulAddF64) : (f ? Op.SubMulF32 : Op.SubMulF64), dst, ma, mb, c);
                return true;
            }
            // a[i] - b[j] (double arrays): both checked loads and the subtraction in one op; the right index has no
            // effects, so evaluating it before the left load changes nothing
            if (!f && b.Op == "-" && b.Left is IndexExpr lx && b.Right is IndexExpr rx && IsPlainElemF64(lx) && IsPlainElemF64(rx) && NoEffects(rx))
            {
                var (la, li) = ArrIdx(lx);
                var (ra, ri) = ArrIdx(rx);
                if (lx.Off != 0 || rx.Off != 0) // a[i + k]: known only after ArrIdx; the plain loads take the offset
                {
                    int lv = Temp(TDouble), rv = Temp(TDouble);
                    EmitElem(Op.LdElem8, lv, la, li, TDouble, lx.Off);
                    EmitElem(Op.LdElem8, rv, ra, ri, TDouble, rx.Off);
                    Emit(Op.SubF64, dst, lv, rv);
                    return true;
                }
                _code.Add(Op.SubElemF64); _code.Add(dst); _code.Add(la); _code.Add(li); _code.Add(ra); _code.Add(ri);
                return true;
            }
            return false;
        }

        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        bool FusedInt(BinaryExpr b, int dst, Type ot)
        {
            // o.f + x / x + o.f (an inline int field of a script object): one op; x has no effects, so it may come first
            foreach (var (fe, other) in new[] { (b.Left, b.Right), (b.Right, b.Left) })
                if (fe is MemberExpr { M: { Kind: MemberKind.ScriptField, SField: { IsRef: false, Inline: true } sf } } fm && (sf.Type == TInt || sf.Type == typeof(uint))
                    && Bind(fe) == ot && Bind(other) == ot && NoEffects(other))
                {
                    int obj = Any(fm.Target), xo = AnyAs(other, ot);
                    Emit(Op.AddOF4, dst, obj, sf.Offset, xo);
                    return true;
                }
            // a*b + c / c + a*b on int / uint: one op (same wraparound)
            if (IsPlainMul(b.Left, ot, out var m))
            {
                int ma = AnyAs(m.Left, ot), mb = AnyAs(m.Right, ot), c = AnyAs(b.Right, ot);
                Emit(Op.MulAddI32, dst, ma, mb, c);
                return true;
            }
            if (IsPlainMul(b.Right, ot, out m))
            {
                int c = AnyAs(b.Left, ot), ma = AnyAs(m.Left, ot), mb = AnyAs(m.Right, ot);
                Emit(Op.MulAddI32, dst, ma, mb, c);
                return true;
            }
            return false;
        }

        /// <summary>Jumps to target when cond evaluates to `when`; otherwise falls through.</summary>
        void Jump(Expr cond, bool when, Label target)
        {
            if (Bind(cond) != TBool) throw new SlimCsException("条件は bool でなければなりません", cond.Pos);
            switch (cond)
            {
                case LitExpr { Value: bool v }:
                    if (v == when) EmitJump(Op.Jmp, target);
                    return;
                case UnaryExpr { Op: "!" } u:
                    Jump(u.Operand, !when, target);
                    return;
                case BinaryExpr { Op: "&&" } b:
                    if (!when) { Jump(b.Left, false, target); Jump(b.Right, false, target); }
                    else { var skip = new Label(); Jump(b.Left, false, skip); Jump(b.Right, true, target); Mark(skip); }
                    return;
                case BinaryExpr { Op: "||" } b:
                    if (when) { Jump(b.Left, true, target); Jump(b.Right, true, target); }
                    else { var skip = new Label(); Jump(b.Left, true, skip); Jump(b.Right, false, target); Mark(skip); }
                    return;
                // x == null / x != null: one null-test branch instead of ConstRef + RefEq + JmpIf
                case BinaryExpr b when b.OpType == typeof(object) && (b.Op == "==" || b.Op == "!=") && b.Lifted == null && b.OpMethod == null
                                       && (b.Right is LitExpr { Value: null } || b.Left is LitExpr { Value: null }):
                {
                    var x = b.Right is LitExpr { Value: null } ? b.Left : b.Right;
                    EmitJump((b.Op == "==") == when ? Op.JmpNull : Op.JmpNotNull, target, Any(x));
                    return;
                }
                case BinaryExpr b when b.OpType == TLong && IsCompare(b.Op) && b.Lifted == null && b.OpMethod == null:
                {
                    string op = when ? b.Op : Negate(b.Op);
                    int l = AnyAs(b.Left, TLong), r = AnyAs(b.Right, TLong);
                    EmitJump(op switch { "<" => Op.JLtI64, "<=" => Op.JLeI64, ">" => Op.JGtI64, ">=" => Op.JGeI64, "==" => Op.JEqI64, _ => Op.JNeI64 }, target, l, r);
                    return;
                }
                case BinaryExpr b when b.OpType == TInt && IsCompare(b.Op) && b.Lifted == null && b.OpMethod == null:
                {
                    string op = when ? b.Op : Negate(b.Op);
                    if (IsIntConst(b.Right, out int imm))
                    {
                        EmitJump(CmpJumpImm(op), target, AnyAs(b.Left, b.OpType), imm);
                        return;
                    }
                    if (IsIntConst(b.Left, out imm))
                    {
                        EmitJump(CmpJumpImm(Mirror(op)), target, AnyAs(b.Right, b.OpType), imm);
                        return;
                    }
                    // a[i] < x / x > a[i] (and > ): one checked load + branch; x has no effects, so reading it first changes nothing
                    {
                        var (ex, other, eop) = b.Left is IndexExpr ? (b.Left as IndexExpr, b.Right, op) : (b.Right as IndexExpr, b.Left, Mirror(op));
                        if (ex != null && (eop == "<" || eop == ">") && ex.ScriptGet == null && Bind(ex) == TInt && ex.Elem == TInt && NoEffects(other))
                        {
                            var (ea, ei) = ArrIdx(ex);
                            if (ex.Off == 0)
                            {
                                int x = AnyAs(other, TInt);
                                EmitJump(eop == "<" ? Op.JLtElem4 : Op.JGtElem4, target, ea, ei, x);
                                return;
                            }
                            int v = Temp(TInt);
                            EmitElem(Op.LdElem4, v, ea, ei, TInt, ex.Off);
                            int o2 = AnyAs(other, TInt);
                            EmitJump(CmpJump(op), target, ReferenceEquals(ex, b.Left) ? v : o2, ReferenceEquals(ex, b.Left) ? o2 : v);
                            return;
                        }
                    }
                    int l = AnyAs(b.Left, b.OpType), r = AnyAs(b.Right, b.OpType);
                    EmitJump(CmpJump(op), target, l, r);
                    return;
                }
            }
            int s = Any(cond);
            EmitJump(when ? Op.JmpIf : Op.JmpIfNot, target, s);
        }

        static bool IsPlainMul(Expr e, Type ot, out BinaryExpr m)
        {
            m = (e as BinaryExpr)!;
            return m != null && m.Op == "*" && m.OpType == ot && m.Type == ot && m.Lifted == null && m.OpMethod == null;
        }

        static bool IsCompare(string op) => op == "<" || op == "<=" || op == ">" || op == ">=" || op == "==" || op == "!=";

        static string Negate(string op) => op switch { "<" => ">=", "<=" => ">", ">" => "<=", ">=" => "<", "==" => "!=", _ => "==" };
        static string Mirror(string op) => op switch { "<" => ">", "<=" => ">=", ">" => "<", ">=" => "<=", _ => op };

        static int CmpJump(string op) => op switch
        {
            "<" => Op.JLtI32, "<=" => Op.JLeI32, ">" => Op.JGtI32, ">=" => Op.JGeI32, "==" => Op.JEqI32, _ => Op.JNeI32,
        };

        static int CmpJumpImm(string op) => op switch
        {
            "<" => Op.JLtI32Imm, "<=" => Op.JLeI32Imm, ">" => Op.JGtI32Imm, ">=" => Op.JGeI32Imm, "==" => Op.JEqI32Imm, _ => Op.JNeI32Imm,
        };

        // ---- statements ----

        /// <summary>`T a = x, b;` / `var a = x;`: each variable declared and set (a zero value without an initializer).</summary>
        void CompileDecl(DeclStmt d)
        {
            if (d.DeclTypeName != null && d.DeclType == null) d.DeclType = ResolveTypeOrThrow(d.DeclTypeName, d.Pos);
            foreach (var (name, init0, pos) in d.Vars)
            {
                var init = init0;
                Type t;
                if (d.DeclType == null)
                {
                    if (init == null) throw new SlimCsException("var の変数には初期値が必要です", pos);
                    if (init is LambdaExpr pl && pl.DelegateType == null && !_hints.ContainsKey(pl.Pos) && !LambdaParamsTyped(pl))
                    {
                        // var f = x => ...; the parameter types come from the first call f(...)
                        Declare(name, typeof(object), pos).Pending = pl;
                        EndStatement();
                        continue;
                    }
                    t = Bind(init);
                    if (t == TNull) throw new SlimCsException("null は var の変数に入れられません (型を書きます)", pos);
                    if (t == TVoid || IsMarker(t)) throw new SlimCsException("値のない式は変数に入れられません", pos);
                }
                else
                {
                    t = d.DeclType;
                    if (init != null)
                    {
                        if (init is MemberExpr && ScriptMethodGroup(init, t) is LambdaExpr mgl) init = mgl; // D d = obj.M; (each pass makes its own lambda)
                        TargetLambda(init, t);
                        var it = Bind(init);
                        if (!ImplicitlyConvertible(it, t) && !ConstFits(init, t)) throw new SlimCsException($"{Name(it)} を {Name(t)} の変数に入れられません (暗黙の変換がありません。キャストを書きます)", pos);
                    }
                }
                var local = Declare(name, t, pos);
                local.Enum ??= EnumTag(d.DeclTypeName);
                if (init is LambdaExpr && typeof(Delegate).IsAssignableFrom(t))
                {
                    // Func<int, int> g = x => ...: only g(...) may read it (NoteRead), then the lambda stays in the run
                    local.LamOnly = true;
                    _lamIntoLocal = true; _lamLocalName = name;
                    try { IntoAs(init, local.Slot, t); } finally { _lamIntoLocal = false; }
                }
                else if (init != null)
                {
                    var iv = StructValue(init, t, name);
                    if (!Recycle(local, iv, d.Pos, t)) IntoAs(iv, local.Slot, t);
                    if (d.DeclTypeName == null) local.Enum ??= EnumOf(init); // var k = Kind.A / arr[i] / F()
                }
                else if (IsScriptStruct(t)) Emit(Op.NewObj, local.Slot, PoolIndex(((ScriptClassType)t).Class)); // a struct variable: a zero value
                else if (t is ScriptClassType { Class: { Value: { } } }) Emit(Op.ZeroBytes, local.Slot, SlotBytes(t)); // a value struct: zero bytes
                else EmitConst(local.Slot, ConvertConstDefault(t), t);
                EndStatement();
            }
        }

        /// <summary>if / else.</summary>
        void CompileIf(IfStmt i)
        {
            var els = new Label();
            Jump(i.Cond, false, els);
            EndStatement();
            Scoped(i.Then);
            if (i.Else != null)
            {
                var end = new Label();
                EmitJump(Op.Jmp, end);
                Mark(els);
                Scoped(i.Else);
                Mark(end);
            }
            else Mark(els);
        }

        /// <summary>while / do-while: a rotated loop (the test at the bottom).</summary>
        void CompileWhile(WhileStmt w)
        {
            var top = new Label();
            var cont = new Label();
            var brk = new Label();
            if (!w.DoWhile) { Jump(w.Cond, false, brk); EndStatement(); } // rotated loop: test once at entry
            Mark(top);
            Step(w.Pos);
            var wenv = BeginInstance(w.Body); // one scope instance per iteration (CompilerClosures)
            _loops.Add((brk, cont, _fins.Count));
            Scoped(w.Body);
            _loops.RemoveAt(_loops.Count - 1);
            EndInstance();
            Mark(cont);
            Jump(w.Cond, true, top);
            EndStatement();
            Mark(brk);
            CloseAfterLoop(wenv);
        }

        /// <summary>for: a rotated loop; invariants widened (WidenInvariants).</summary>
        void CompileFor(ForStmt f)
        {
            int mark = PushScope();
            foreach (var x in f.Init) Statement(x);
            var savedWiden = _widen;
            WidenInvariants(f);
            var top = new Label();
            var cont = new Label();
            var brk = new Label();
            if (f.Cond != null) { Jump(f.Cond, false, brk); EndStatement(); } // rotated loop
            Mark(top);
            Step(f.Pos);
            var fenv = BeginInstance(f.Body); // (the loop's own variables are one per loop, as in C#)
            _loops.Add((brk, cont, _fins.Count));
            Scoped(f.Body);
            _loops.RemoveAt(_loops.Count - 1);
            EndInstance();
            Mark(cont);
            foreach (var it in f.Iter)
            {
                Statement(new ExprStmt { Pos = it.Pos, E = it });
            }
            if (f.Cond != null) Jump(f.Cond, true, top);
            else EmitJump(Op.Jmp, top);
            EndStatement();
            Mark(brk);
            CloseAfterLoop(fenv);
            _widen = savedWiden;
            PopScope(mark);
        }

        /// <summary>switch: the value in a hidden local, a test per label, then the sections in order (fall through to break).</summary>
        void CompileSwitch(SwitchStmt sw)
        {
            int mark = PushScope();
            var vt = Bind(sw.Value);
            if (vt == TVoid || vt == TNull || IsMarker(vt)) throw new SlimCsException("switch には値が必要です", sw.Pos);
            // the value lives in a hidden local (temps do not survive statements)
            string name = "$sw" + _hidden++;
            var local = Declare(name, vt, sw.Pos);
            IntoAs(sw.Value, local.Slot, vt);
            EndStatement();
            var brk = new Label();
            Label? def = null;
            var entries = new Label[sw.Sections.Count];
            var decls = new (string Name, Type Type, int Slot)?[sw.Sections.Count]; // a section's pattern variable
            var patVars = new List<Local>?[sw.Sections.Count]; // `is` variables of its test / guard (case X x when x.T is Y y: y in the body)
            for (int i = 0; i < entries.Length; i++)
            {
                entries[i] = new Label();
                foreach (var lab in sw.Sections[i].Labels)
                {
                    if (lab == null) { def = entries[i]; continue; }
                    if (lab is PatternLabel pl)
                    {
                        pl.Hole.Slot = local.Slot; pl.Hole.Type = vt;
                        if (pl.Decl == null && pl.Guard == null && pl.Test != null)
                        {
                            if (Bind(pl.Test) != TBool) throw new SlimCsException("このパターンは値と比べられません", pl.Pos);
                            Jump(pl.Test, true, entries[i]);
                            EndStatement();
                            continue;
                        }
                        var next = new Label();
                        if (pl.Test != null)
                        {
                            if (Bind(pl.Test) != TBool) throw new SlimCsException("このパターンは値と比べられません", pl.Pos);
                            Jump(pl.Test, false, next);
                            EndStatement(); // (the guard may declare `is` variables: no temps below them)
                        }
                        int m = PushScope();
                        if (pl.Decl != null)
                        {
                            var dt = pl.DeclType == null ? vt : ResolveTypeOrThrow(pl.DeclType, pl.Pos);
                            if (sw.Sections[i].Labels.Count > 1) throw new SlimCsException("変数を宣言する case は 1 つのセクションに 1 つだけです", pl.Pos);
                            int slot = local.Slot;
                            if (pl.DeclType != null && !IsRef(dt) && dt != vt)
                            {
                                // case int i: on an object: i is its own local, unboxed once the test passed
                                var own = Declare("$case" + _hidden++, dt, pl.Pos);
                                IntoAs(new CastExpr { Pos = pl.Pos, Operand = pl.Hole, To = dt }, own.Slot, dt);
                                EndStatement();
                                slot = own.Slot;
                            }
                            Alias(pl.Decl, dt, slot);
                            decls[i] = (pl.Decl, dt, slot);
                        }
                        if (pl.Guard != null)
                        {
                            if (Bind(pl.Guard) != TBool) throw new SlimCsException("when の条件は bool でなければなりません", pl.Guard.Pos);
                            Jump(pl.Guard, false, next);
                        }
                        for (int k = m; k < _scopeNames.Count; k++)
                            if (_locals.TryGetValue(_scopeNames[k], out var pv) && !pv.Alias) (patVars[i] ??= new List<Local>()).Add(pv); // (is / out variables of the guard)
                        PopAliases(m);
                        EmitJump(Op.Jmp, entries[i]);
                        Mark(next);
                        EndStatement();
                        continue;
                    }
                    Jump(new BinaryExpr { Pos = lab.Pos, Op = "==", Left = new NameExpr { Pos = lab.Pos, Name = name }, Right = lab }, true, entries[i]);
                    EndStatement();
                }
            }
            EmitJump(Op.Jmp, def ?? brk);
            _loops.Add((brk, null!, _fins.Count));
            for (int i = 0; i < entries.Length; i++)
            {
                Mark(entries[i]);
                if (decls[i] != null || patVars[i] != null)
                {
                    int m = PushScope();
                    if (decls[i] is (string dn, Type dty, int dslot)) Alias(dn, dty, dslot);
                    if (patVars[i] != null) foreach (var pv in patVars[i]!) Alias(pv.Name, pv.Type, pv.Slot);
                    foreach (var x in sw.Sections[i].Body) Statement(x);
                    PopScope(m);
                }
                else foreach (var x in sw.Sections[i].Body) Statement(x);
            }
            _loops.RemoveAt(_loops.Count - 1);
            Mark(brk);
            PopScope(mark);
        }

        /// <summary>throw x; / throw; (in a catch).</summary>
        void CompileThrow(ThrowStmt th)
        {
            if (th.Value == null)
            {
                if (_catchEx.Count == 0) throw new SlimCsException("catch の外で throw; は使えません", th.Pos);
                Emit(Op.Rethrow, _catchEx[_catchEx.Count - 1]);
            }
            else
            {
                EmitThrow(th.Value, th.Pos);
            }
            EndStatement();
        }

        void Statement(Stmt s)
        {
            EnoughStack(s.Pos);
            if ((s is WhileStmt || s is ForStmt || s is ForeachStmt) && !ReferenceEquals(s, _sbLoop) && StringBuilderLoop(s)) return;
            switch (s)
            {
                case BlockStmt b:
                {
                    int mark = PushScope();
                    HoistFunctions(b.Body);
                    foreach (var x in b.Body) Statement(x);
                    PopScope(mark);
                    return;
                }
                case EmptyStmt _:
                    return;
                case EnumDeclStmt:
                case TypeAliasStmt:
                    return;
                case ClassDeclStmt cd:
                    foreach (var (_, f) in cd.Methods) FuncDecl(f);
                    return;
                case FuncDeclStmt fd:
                    FuncDecl(fd);
                    return;
                case UsingStmt us:
                    // the newest first; it stays with the engine for the scripts parsed later
                    _usings.Remove(us.Namespace); _usings.Insert(0, us.Namespace); _ownUsings.Add(us.Namespace); TypeNamesChanged();
                    if (_engine != null) { _engine.Namespaces.Remove(us.Namespace); _engine.Namespaces.Insert(0, us.Namespace); }
                    return;
                case UsingDeclStmt ud: // not in a statement list (the body of an if): nothing follows it
                    Statement(Parser.UsingOf(ud));
                    return;
                case ExprStmt ys when IsYield(ys.E, out bool ybrk): // (CompilerIterators)
                    Yield((CallExpr)ys.E, ybrk);
                    return;
                case ReturnStmt ir when _itSlot >= 0 && !(_inlineRet is { } iir && iir.LamDepth == _lamDepth): // (a function inlined into the iterator returns to its call)
                    throw new SlimCsException("反復子では return ではなく yield break を使います", ir.Pos);
                case ExprStmt es:
                    if (es.IsResult && InferTop) { InferredResult(es.E); EndStatement(); return; }
                    Bind(es.E);
                    if (es.E is AssignExpr || es.E is UnaryExpr { Op: "++" } || es.E is UnaryExpr { Op: "--" } || es.E is CallExpr || es.E.Type == TVoid) Into(es.E, -1);
                    else Any(es.E);
                    EndStatement();
                    return;
                case DeclStmt d:
                    CompileDecl(d);
                    return;
                case IfStmt i:
                    CompileIf(i);
                    return;
                case WhileStmt w:
                    CompileWhile(w);
                    return;
                case ForStmt f:
                    CompileFor(f);
                    return;
                case SwitchStmt sw:
                    CompileSwitch(sw);
                    return;
                case TryStmt ts:
                    Try(ts);
                    return;
                case ThrowStmt th:
                    CompileThrow(th);
                    return;
                case ForeachStmt fe:
                    Foreach(fe);
                    return;
                case CheckedStmt cks:
                {
                    bool was = _checked; _checked = cks.On;
                    try { Statement(cks.Body); } finally { _checked = was; }
                    return;
                }
                case BreakStmt br:
                    if (_loops.Count == 0) throw new SlimCsException("ループの外で break は使えません", br.Pos);
                    LeaveFinallies(_loops[_loops.Count - 1].Fin);
                    EmitJump(Op.Jmp, _loops[_loops.Count - 1].Break);
                    return;
                case ContinueStmt co:
                {
                    int li = _loops.Count - 1;
                    while (li >= 0 && _loops[li].Continue == null) li--; // a switch has no continue target
                    if (li < 0) throw new SlimCsException("ループの外で continue は使えません", co.Pos);
                    LeaveFinallies(_loops[li].Fin);
                    EmitJump(Op.Jmp, _loops[li].Continue);
                    return;
                }
                case ReturnStmt r when _inlineRet is { } ir && ir.LamDepth == _lamDepth:
                    // in an inlined body: the result into the call's slot, then past the body
                    if (r.Value != null && ir.Dst >= 0)
                    {
                        int sv = _recycle; _recycle = ir.Recycle;
                        try { IntoAs(StructValue(r.Value, ir.Ret), ir.Dst, ir.Ret); }
                        finally { _recycle = sv; }
                    }
                    else if (r.Value != null) Into(r.Value, -1);
                    EndStatement();
                    EmitJump(Op.Jmp, ir.End);
                    return;
                case ReturnStmt ar when _asyncIt >= 0: // (CompilerAsync)
                    AsyncReturn(ar.Value, ar.Pos);
                    return;
                case ReturnStmt r:
                    if (InferTop)
                    {
                        if (r.Value != null) InferredResult(r.Value);
                        else if (!_final) _resTypes.Add(TVoid);
                        else if (_result != null) Emit(Op.ConstRef, 0, PoolIndex(null));
                    }
                    else if (r.Value == null)
                    {
                        if (_result != null && !_void) throw new SlimCsException("return に値が必要です", r.Pos);
                        _sawVoidReturn = true;
                    }
                    else
                    {
                        if (_void) throw new SlimCsException("値を返さない関数で return に値は書けません", r.Pos);
                        if (_sawVoidReturn) throw new SlimCsException("return に値が必要です", r.Pos);
                        ReturnValue(r.Value);
                    }
                    for (int k = _enums.Count - 1; k >= 0; k--) if (_enums[k].Depth == _lamDepth) DisposeEnumerator(_enums[k].E);
                    EndStatement();
                    LeaveFinallies(0);
                    EmitJump(Op.Jmp, _end);
                    EndStatement();
                    return;
                case SpliceStmt sp: // (a, b) = .. as the body of an if (not in a statement list)
                    foreach (var x in sp.Body) Statement(x);
                    return;
            }
            throw new InvalidOperationException(s.GetType().Name);
        }

        /// <summary>The constant for default(t): null for reference types and structs (zeroed).</summary>
        static object? ConvertConstDefault(Type t) =>
            IsBoxedStruct(t) ? Activator.CreateInstance(t) : IsRef(t) || IsStruct(t) ? null : t == TBool ? (object)false : t.IsEnum ? (KindOf(t) == Kind.I64 ? (object)0L : 0) : ConvertConst(0, t);

        void Scoped(Stmt s)
        {
            int mark = PushScope();
            Statement(s);
            PopScope(mark);
        }

        void ReturnValue(Expr e)
        {
            if (_result != null) TargetLambda(e, _result);
            var t = Bind(e);
            if (e is ThrowExpr) { Into(e, -1); return; } // `=> throw ...`: no value
            if (t == TVoid && _result == null) { Into(e, -1); return; }
            if (t == TVoid || IsMarker(t)) throw new SlimCsException("値のない式です", e.Pos);
            if (_result == null && _lamDepth == 0 && SlotBytes(t) > _resBytes) throw new SlimCsException($"結果の構造体 '{t.Name}' が大きすぎます", e.Pos);
            if (_result == null) _result = t;
            if (!ImplicitlyConvertible(t, _result) && !ConstFits(e, _result)) throw new SlimCsException($"{Name(t)} を戻り値の型 {Name(_result)} にできません", e.Pos);
            var rv = StructValue(e, _result);
            int saved = _recycle;
            // a function's struct result: made in the box its caller passed (the return box), if any
            if (_lamDepth > 0 && _curFn != null && IsScriptStruct(_result) && !(rv is StructCopyExpr { Operand: { } })) _recycle = -2;
            try { IntoAs(rv, IsRef(_result) ? _resRef : _resVal, _result); }
            finally { _recycle = saved; }
        }

        // ---- the result of a script that declares no result type (Run / Evaluate) ----

        bool _captures;                                     // a lambda uses a variable declared outside it
        // A delegate that may outlive the run: an anonymous lambda, or a declared function's delegate read as a value
        // (f = G, list.Sort(G)). Without either, only direct calls run the functions, all inside the run, so the frame can
        // be reused even when a function reads a variable of the code around it (docs/PERF_NOTES.md (GC P1-1)).
        bool _anonLambda, _fnValue;
        string? _lamLocalName; // its name (CompilerClosures: a local only called needs no closure)
        bool _lamIntoLocal;  // compiling the lambda initializer of a LamOnly local (IntoLambda does not count it)
        NameExpr? _calleeRecv; // the delegate of the call being emitted (`g` in g(x)): reading it is a call, not an escape

        /// <summary>A variable read as a value: a function's or a lambda variable's delegate may leave the run.</summary>
        void NoteRead(NameExpr n)
        {
            if (!(n.Local is { } l)) return; // (a host member of a class with a host base: NameExpr.Via)
            if (l.Func != null) _fnValue = true;
            else if (l.LamOnly && !ReferenceEquals(n, _calleeRecv)) _anonLambda = true;
        }
        bool _inferTop;                                     // the script's result type is inferred
        readonly List<Type> _resTypes = new List<Type>();   // pass 1: the types of everything that can be the result
        bool InferTop => _inferTop && _lamDepth == 0;

        /// <summary>
        /// Marks the expression statements that can be the last one a run evaluates (their value is the script's result).
        /// Walks backwards and stops at a statement that always gives a result. Returns whether the list always gives one.
        /// </summary>
        static bool MarkResults(List<Stmt> list)
        {
            for (int i = list.Count - 1; i >= 0; i--) if (MarkResult(list[i])) return true;
            return false;
        }

        static bool MarkResult(Stmt s)
        {
            switch (s)
            {
                case ExprStmt e: e.IsResult = true; return true;
                case BlockStmt b: return MarkResults(b.Body);
                case ReturnStmt _: case ThrowStmt _: return true;
                case IfStmt i:
                {
                    bool then = MarkResult(i.Then);
                    return i.Else != null && MarkResult(i.Else) && then;
                }
                case WhileStmt _: case ForStmt _: case ForeachStmt _: case TryStmt _: case SwitchStmt _:
                    MarkAll(s); // any of them can be the last one (break, continue, zero iterations, an exception)
                    return false;
            }
            return false;
        }

        static void MarkAll(Stmt? s)
        {
            switch (s)
            {
                case ExprStmt e: e.IsResult = true; break;
                case BlockStmt b: foreach (var x in b.Body) MarkAll(x); break;
                case IfStmt i: MarkAll(i.Then); MarkAll(i.Else); break;
                case WhileStmt w: MarkAll(w.Body); break;
                case ForStmt f: MarkAll(f.Body); break;
                case ForeachStmt fe: MarkAll(fe.Body); break;
                case TryStmt t:
                    MarkAll(t.Try);
                    foreach (var c in t.Catches) MarkAll(c.Body);
                    break; // not the finally: `using` puts its Dispose call there
                case SwitchStmt sw: foreach (var sec in sw.Sections) foreach (var x in sec.Body) MarkAll(x); break;
            }
        }

        /// <summary>A value that may be the script's result (a top-level `return e;` or a marked expression statement).</summary>
        void InferredResult(Expr e)
        {
            var t = Bind(e);
            if (IsMarker(t)) throw new SlimCsException("値のない式です", e.Pos);
            bool statement = t == TVoid || e is AssignExpr || e is CallExpr || e is UnaryExpr { Op: "++" } || e is UnaryExpr { Op: "--" };
            if (_tags)
            {
                // one pass: written as the value's own type; Compile3Body checks that the decided type is that type
                // (else it compiles again in two passes: results of different types are boxed)
                _resTypes.Add(t);
                if (t == TVoid) Into(e, -1);
                else if (t == TNull) IntoAs(e, 0, typeof(object));
                else if (!IsRef(t) && SlotBytes(t) > _resBytes) throw new TagOverflow(); // (a big struct: object)
                else IntoAs(e, 0, t);
                return;
            }
            if (!_final)
            {
                _resTypes.Add(t);
                if (t == TVoid) Into(e, -1); else Any(e);
                Temp(typeof(object)); // pass 2 may box the value here
                return;
            }
            if (_result == null || t == TVoid)
            {
                if (statement) Into(e, -1); else Any(e);
                if (_result != null) Emit(Op.ConstRef, 0, PoolIndex(null)); // the result is an object: no value is null
                return;
            }
            IntoAs(e, 0, _result);
        }

        int PushScope() => _scopeNames.Count;

        void PopScope(int mark)
        {
            for (int i = _scopeNames.Count - 1; i >= mark; i--)
            {
                var l = _locals[_scopeNames[i]];
                _locals.Remove(l.Name);
                for (int k = _shadowed.Count - 1; k >= 0; k--)
                    if (_shadowed[k].Name == l.Name) { _locals[l.Name] = _shadowed[k]; _shadowed.RemoveAt(k); break; }
                if (l.Alias || l.Fixed || l.InCap) { } else if (IsRef(l.Type)) _localRef--; else _localVal -= l.Size;
            }
            _scopeNames.RemoveRange(mark, _scopeNames.Count - mark);
            // captured variables' slots stay theirs (CompilerClosures)
            if (_localVal < _pinVal) _localVal = _pinVal;
            if (_localRef < _pinRef) _localRef = _pinRef;
            EndStatement();
        }
    }
}
