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
            TBool = typeof(bool), TChar = typeof(char), TString = typeof(string), TNull = typeof(NullType);

        readonly List<int> _code = new List<int>(256);
        readonly List<object?> _pool = new List<object?>();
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

        Compiler(Type? result, bool isVoid, Dictionary<long, int>? consts)
        {
            _result = result;
            _void = isVoid;
            _final = consts != null;
            _consts = consts ?? new Dictionary<long, int>();
            _resBytes = result != null ? Math.Max(8, SlotBytes(result)) : isVoid ? 8 : 64;
            _localVal = _val = _maxVal = _outerMaxVal = _resBytes + (_final ? 8 * _consts.Count : 0);
            _outerMaxRef = 1;
        }

        public static ScriptProgram Compile(string source, string[] paramNames, Type[] paramTypes, Type? result, bool isVoid)
        {
            var stmts = Parser.Parse(source);
            // pass 1 discovers the constants, pass 2 emits with the constant slots reserved
            var c1 = Compile(stmts, source, paramNames, paramTypes, result, isVoid, null, -1, -1);
            var consts = c1._consts;
            stmts = Parser.Parse(source); // the binder annotates the AST, so start fresh
            // pass 2 lays out the constants first, which shifts every value slot by 8 * consts
            var c = Compile(stmts, source, paramNames, paramTypes, result, isVoid, consts, c1._outerMaxVal + 8 * consts.Count, c1._outerMaxRef, c1._lamSizes);
            var constInit = new long[c._resBytes / 8 + consts.Count];
            foreach (var kv in consts) constInit[kv.Value / 8] = kv.Key;
            var resType = isVoid ? typeof(void) : c._result ?? typeof(void);
            // Throw / CallFin / ... exist only in Vm.ExecEh: any program that uses them runs there (even with an empty table)
            EhEntry[]? eh = c._eh.Count == 0 && !c._ehOps ? null : c._eh.ToArray();
            if (eh != null) foreach (var o in c._pool) if (o is LambdaInfo li) li.Eh = eh;
            return new ScriptProgram(c._code.ToArray(), c._pool.ToArray(), c._maxVal, c._maxRef, resType, c._paramSlots, constInit) { Eh = eh };
        }

        int[] _paramSlots = Array.Empty<int>();

        static Compiler Compile(List<Stmt> stmts, string source, string[] paramNames, Type[] paramTypes, Type? result, bool isVoid, Dictionary<long, int>? consts, int lamVal, int lamRef, List<(int Val, int Ref)>? lamSizes = null)
        {
            var c = new Compiler(result, isVoid, consts);
            c._lamVal = lamVal; c._lamRef = lamRef;
            if (lamSizes != null) c._lamSizesIn = lamSizes;
            // types the host passes in are nameable without a `using`
            foreach (var t in paramTypes) if (t.Namespace != null && !c._usings.Contains(t.Namespace)) c._usings.Add(t.Namespace);
            if (result?.Namespace != null && !c._usings.Contains(result.Namespace)) c._usings.Add(result.Namespace);
            var paramSlots = new int[paramNames.Length];
            for (int i = 0; i < paramNames.Length; i++)
            {
                if (!IsSupported(paramTypes[i])) throw new SlimCsException($"unsupported parameter type {paramTypes[i]}", 0);
                paramSlots[i] = c.Declare(paramNames[i], paramTypes[i], 0).Slot;
            }
            if (result != null && !IsSupported(result)) throw new SlimCsException($"unsupported result type {result}", 0);
            if (result == null && !isVoid)
            {
                // Run(): paths that never produce a value read zeros / null
                c.Emit(Op.Const, 0, 0, 0);
                c.Emit(Op.ConstRef, 0, c.PoolIndex(null));
            }
            for (int i = 0; i < stmts.Count; i++)
            {
                if (i == stmts.Count - 1 && !isVoid && stmts[i] is ExprStmt last)
                {
                    c.ReturnValue(last.E);
                    c.EndStatement();
                }
                else c.Statement(stmts[i]);
            }
            if (result != null && !(stmts.Count > 0 && (stmts[stmts.Count - 1] is ExprStmt || stmts[stmts.Count - 1] is ReturnStmt)))
                throw new SlimCsException("script must end with a return or an expression", source.Length);
            c.Mark(c._end);
            c.Emit(Op.Ret);
            c._paramSlots = paramSlots;
            return c;
        }

        static long Bits(object v) => v switch
        {
            int i => i,
            long l => l,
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
            slot = _resBytes + 8 * _consts.Count;
            _consts.Add(bits, slot);
            return slot;
        }

        // ---- types ----

        /// <summary>Types a script value can have: int/long/float/double/bool/char (+ int/long enums), unmanaged structs, reference types.</summary>
        internal static bool IsSupported(Type t)
        {
            if (t == TInt || t == TLong || t == TFloat || t == TDouble || t == TBool || t == TChar) return true;
            if (t.IsByRef || t.IsPointer || t == typeof(void) || t.ContainsGenericParameters) return false;
            if (t.IsEnum) { var u = Enum.GetUnderlyingType(t); return u == TInt || u == TLong; }
            if (t.IsValueType) return IsUnmanagedStruct(t);
            return true;
        }

        static Kind KindOf(Type t)
        {
            if (t == TInt || t == TBool || t == TChar) return Kind.I32;
            if (t == TLong) return Kind.I64;
            if (t == TFloat) return Kind.F32;
            if (t == TDouble) return Kind.F64;
            if (t.IsEnum) return Enum.GetUnderlyingType(t) == TLong ? Kind.I64 : Kind.I32;
            if (t.IsValueType && !t.IsPrimitive && t != TNull) return Kind.Struct;
            return Kind.Ref;
        }

        static bool IsRef(Type t) => KindOf(t) == Kind.Ref;

        static int Rank(Type t) =>
            t == TChar ? 1 : t == TInt ? 2 : t == TLong ? 3 : t == TFloat ? 4 : t == TDouble ? 5 : 0;

        static bool IsNumeric(Type t) => Rank(t) > 0;
        static bool IsIntegral(Type t) => t == TChar || t == TInt || t == TLong;

        static Type Promote(Type a, Type b)
        {
            var t = Rank(a) >= Rank(b) ? a : b;
            return t == TChar ? TInt : t;
        }

        static bool ImplicitlyConvertible(Type from, Type to)
        {
            if (from == to) return true;
            if (from == TNull) return IsRef(to);
            if (IsNumeric(from) && IsNumeric(to)) return to != TChar && Rank(from) < Rank(to);
            if (IsRef(from) && IsRef(to) && !IsMarker(from)) return to.IsAssignableFrom(from); // reference upcast
            return false;
        }

        static bool ExplicitlyConvertible(Type from, Type to) =>
            ImplicitlyConvertible(from, to) || (IsNumeric(from) && IsNumeric(to))
            || (from.IsEnum && IsIntegral(to)) || (IsIntegral(from) && to.IsEnum) || (from.IsEnum && to.IsEnum);

        static string Name(Type t) => t == TNull ? "null" : t.Name;

        // ---- emit helpers ----

        void Emit(int op) => _code.Add(op);
        void Emit(int op, int a) { _code.Add(op); _code.Add(a); }
        int _lastMov = -1; // position of the last Mov (Mov; Mov => Mov2 peephole)

        void Emit(int op, int a, int b)
        {
            if (op == Op.Mov || op == Op.Mov4)
            {
                if (_lastMov >= 0 && _lastMov == _code.Count - 3 && _barrier <= _lastMov && _code[_lastMov] == op)
                {
                    _code[_lastMov] = op == Op.Mov ? Op.Mov2 : Op.Mov4x2;
                    _code.Add(a); _code.Add(b);
                    _lastMov = -1;
                    return;
                }
                _lastMov = _code.Count;
            }
            _code.Add(op); _code.Add(a); _code.Add(b);
        }
        void Emit(int op, int a, int b, int c) { _code.Add(op); _code.Add(a); _code.Add(b); _code.Add(c); }

        int _lastInc = -1; // position of the last IncI32 (for the loop back-edge peephole)
        int _barrier;      // code position of the last label; no fusion across it

        void EmitJump(int op, Label l, params int[] args)
        {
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
            int i = _pool.IndexOf(v);
            if (i < 0) { i = _pool.Count; _pool.Add(v); }
            return i;
        }

        int Temp(Type t)
        {
            if (IsRef(t)) { int r = _ref++; if (_ref > _maxRef) _maxRef = _ref; if (_ref > _outerMaxRef) _outerMaxRef = _ref; return r; }
            int v = _val; _val += SlotBytes(t); if (_val > _maxVal) _maxVal = _val; if (_val > _outerMaxVal) _outerMaxVal = _val; return v;
        }

        Local Declare(string name, Type t, int pos)
        {
            if (_locals.ContainsKey(name)) throw new SlimCsException($"variable '{name}' is already defined", pos);
            var l = new Local { Name = name, Type = t };
            if (IsRef(t)) { l.Slot = _localRef++; if (_localRef > _maxRef) _maxRef = _localRef; }
            else { l.Slot = _localVal; l.Size = SlotBytes(t); _localVal += l.Size; if (_localVal > _maxVal) _maxVal = _localVal; }
            _val = Math.Max(_val, _localVal); _ref = Math.Max(_ref, _localRef);
            _outerMaxVal = Math.Max(_outerMaxVal, _localVal); _outerMaxRef = Math.Max(_outerMaxRef, _localRef);
            _locals.Add(name, l);
            _scopeNames.Add(name);
            return l;
        }

        void EndStatement() { _val = _localVal; _ref = _localRef; }

        void EmitConst(int dst, object? v, Type t)
        {
            if (IsRef(t)) { Emit(Op.ConstRef, dst, PoolIndex(v)); return; }
            if (IsStruct(t)) { Emit(Op.ZeroBytes, dst, SlimBindings.SizeOf(t)); return; } // only default(T) constants
            long bits = Bits(v!);
            if (Is32(t)) Emit(Op.Const4, dst, (int)bits);
            else Emit(Op.Const, dst, (int)bits, (int)(bits >> 32));
        }

        static object ConvertConst(object v, Type to)
        {
            if (v is float || v is double)
            {
                double d = v is float f ? f : (double)v;
                if (to == TInt) return (int)d;
                if (to == TLong) return (long)d;
                if (to == TFloat) return (float)d;
                if (to == TDouble) return d;
                if (to == TChar) return (char)(int)d;
            }
            else
            {
                long l = v is char c ? c : v is int i ? i : (long)v;
                if (to == TInt) return (int)l;
                if (to == TLong) return l;
                if (to == TFloat) return (float)l;
                if (to == TDouble) return (double)l;
                if (to == TChar) return (char)l;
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
            else Emit(Op.MovBytes, dst, src, n);
        }

        /// <summary>dst(to) = (to)src(from)</summary>
        void EmitConvert(int dst, int src, Type from, Type to)
        {
            if (from == to) { EmitMove(dst, src, to); return; }
            if (to == TString)
            {
                if (from == TNull) { EmitMove(dst, src, to); return; }
                int op = from == TBool ? Op.ToStrBool : from == TChar ? Op.ToStrChar : KindOf(from) switch
                {
                    Kind.I32 => Op.ToStrI32,
                    Kind.I64 => Op.ToStrI64,
                    Kind.F32 => Op.ToStrF32,
                    _ => Op.ToStrF64,
                };
                Emit(op, dst, src);
                return;
            }
            Kind kf = KindOf(from), kt = KindOf(to);
            if (kf == kt || IsRef(to)) EmitMove(dst, src, to);
            else Emit(ConvOp(kf, kt), dst, src);
            if (to == TChar) Emit(Op.ToChar, dst, dst);
        }

        // ---- binding ----

        Type Bind(Expr e)
        {
            if (e.Type != null) return e.Type;
            switch (e)
            {
                case NameExpr n:
                    if (!_locals.TryGetValue(n.Name, out var l)) return BindNonLocalName(n);
                    n.Local = l;
                    return n.Type = l.Type;
                case MemberExpr me:
                    return BindMember(me);
                case CallExpr ce2:
                    return BindCall(ce2);
                case NewExpr ne:
                    return BindNew(ne);
                case IndexExpr ix:
                    return BindIndex(ix);
                case LambdaExpr lam:
                    return lam.Type = lam.DelegateType ?? throw new SlimCsException("a lambda can only be passed to a delegate-typed parameter", lam.Pos);
                case RefArgExpr ra:
                    if (ra.Operand == null) throw new SlimCsException("'out' variable declaration is only allowed as a method argument", ra.Pos);
                    return ra.Type = Bind(ra.Operand);
                case NewArrayExpr na:
                    return BindNewArray(na);
                case UnaryExpr u:
                {
                    var t = Bind(u.Operand);
                    switch (u.Op)
                    {
                        case "-":
                        case "+":
                            if (!IsNumeric(t)) break;
                            return u.Type = t == TChar ? TInt : t;
                        case "!":
                            if (t != TBool) break;
                            return u.Type = TBool;
                        case "~":
                            if (!IsIntegral(t)) break;
                            return u.Type = t == TChar ? TInt : t;
                        case "++":
                        case "--":
                            if (!TryPlace(u.Operand, out _) && !(u.Operand is IndexExpr)) throw new SlimCsException($"operand of '{u.Op}' must be a variable or a field of a struct variable", u.Pos);
                            if (!IsNumeric(t)) break;
                            return u.Type = t;
                    }
                    if (u.Op == "-" && t.GetMethod("op_UnaryNegation", new[] { t }) is System.Reflection.MethodInfo neg) { u.OpMethod = neg; return u.Type = neg.ReturnType; }
                    throw new SlimCsException($"operator '{u.Op}' cannot be applied to {Name(t)}", u.Pos);
                }
                case BinaryExpr b:
                    return BindBinary(b);
                case AssignExpr a:
                {
                    var tt = Bind(a.Target);
                    if (a.Target is MemberExpr tm && !(tm.M!.Kind == MemberKind.StructField || tm.M.Kind == MemberKind.Field || tm.M.Kind == MemberKind.Property))
                        throw new SlimCsException($"cannot assign to '{tm.Name}'", a.Pos);
                    if (a.Target is NameExpr tn && tn.Local == null) throw new SlimCsException($"cannot assign to '{tn.Name}'", a.Pos);
                    if (a.Op == "=")
                    {
                        TargetLambda(a.Value, tt);
                        var vt = Bind(a.Value);
                        if (!ImplicitlyConvertible(vt, tt)) throw new SlimCsException($"cannot convert {Name(vt)} to {Name(tt)}", a.Pos);
                    }
                    else
                    {
                        var bin = new BinaryExpr { Pos = a.Pos, Op = a.Op.Substring(0, a.Op.Length - 1), Left = a.Target, Right = a.Value };
                        var bt = BindBinary(bin);
                        if (!ExplicitlyConvertible(bt, tt) || (bt == TString) != (tt == TString) || (IsStruct(tt) && bt != tt))
                            throw new SlimCsException($"cannot convert {Name(bt)} to {Name(tt)}", a.Pos);
                        a.Compound = bin;
                    }
                    return a.Type = tt;
                }
                case CondExpr c:
                {
                    if (Bind(c.Cond) != TBool) throw new SlimCsException("condition must be bool", c.Cond.Pos);
                    var ta = Bind(c.Then);
                    var tb = Bind(c.Else);
                    if (ImplicitlyConvertible(tb, ta)) return c.Type = ta;
                    if (ImplicitlyConvertible(ta, tb)) return c.Type = tb;
                    throw new SlimCsException($"no conversion between {Name(ta)} and {Name(tb)}", c.Pos);
                }
                case CastExpr ce:
                {
                    var t = Bind(ce.Operand);
                    if (!ExplicitlyConvertible(t, ce.To)) throw new SlimCsException($"cannot convert {Name(t)} to {Name(ce.To)}", ce.Pos);
                    return ce.Type = ce.To;
                }
            }
            throw new InvalidOperationException(e.GetType().Name);
        }

        Type BindBinary(BinaryExpr b)
        {
            var l = Bind(b.Left);
            var r = Bind(b.Right);
            if (b.Op != "&&" && b.Op != "||" && (IsStruct(l) || IsStruct(r) || (IsRef(l) && l != TString && l != TNull) || (IsRef(r) && r != TString && r != TNull)))
            {
                if (FindOperator(b.Op, b.Left, b.Right) is System.Reflection.MethodInfo op) { b.OpMethod = op; return b.Type = op.ReturnType; }
                if ((b.Op == "==" || b.Op == "!=") && IsRef(l) && IsRef(r)) { b.OpType = typeof(object); return b.Type = TBool; }
            }
            if (l.IsEnum || r.IsEnum)
            {
                if (l == r && (b.Op == "==" || b.Op == "!=")) { b.OpType = KindOf(l) == Kind.I64 ? TLong : TInt; return b.Type = TBool; }
                if (l == r && (b.Op == "&" || b.Op == "|" || b.Op == "^")) { b.OpType = KindOf(l) == Kind.I64 ? TLong : TInt; return b.Type = l; }
            }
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
                    if (!IsNumeric(l) || !IsNumeric(r)) break;
                    b.OpType = Promote(l, r);
                    return b.Type = b.OpType;
                case "&":
                case "|":
                case "^":
                    if (l == TBool && r == TBool) { b.OpType = TBool; return b.Type = TBool; }
                    if (!IsIntegral(l) || !IsIntegral(r)) break;
                    b.OpType = Promote(l, r);
                    return b.Type = b.OpType;
                case "<<":
                case ">>":
                    if (!IsIntegral(l) || !IsIntegral(r) || r == TLong) break;
                    b.OpType = l == TChar ? TInt : l;
                    return b.Type = b.OpType;
                case "<":
                case ">":
                case "<=":
                case ">=":
                    if (!IsNumeric(l) || !IsNumeric(r)) break;
                    b.OpType = Promote(l, r);
                    return b.Type = TBool;
                case "==":
                case "!=":
                    if (IsNumeric(l) && IsNumeric(r)) b.OpType = Promote(l, r);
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
            throw new SlimCsException($"operator '{b.Op}' cannot be applied to {Name(l)} and {Name(r)}", b.Pos);
        }

        // ---- expressions ----

        /// <summary>Returns a slot holding the value of e (a local's own slot when possible).</summary>
        int Any(Expr e)
        {
            Bind(e);
            if (e is NameExpr n) return n.Local!.Slot;
            if (e is MemberExpr me) return AnyMember(me);
            if (e is LitExpr lit && lit.Value != null && !IsRef(e.Type!)) return ConstSlot(lit.Value);
            int t = Temp(e.Type!);
            Into(e, t);
            return t;
        }

        /// <summary>Returns a slot holding e converted to type t.</summary>
        int AnyAs(Expr e, Type t)
        {
            var et = Bind(e);
            if (et == t) return Any(e);
            if (e is LitExpr lit && lit.Value != null && IsNumeric(et) && IsNumeric(t)) return ConstSlot(ConvertConst(lit.Value, t));
            int tmp = Temp(t);
            IntoAs(e, tmp, t);
            return tmp;
        }

        void IntoAs(Expr e, int dst, Type t)
        {
            var et = Bind(e);
            if (et == t) { Into(e, dst); return; }
            if (e is LitExpr lit && lit.Value != null && IsNumeric(et) && IsNumeric(t))
            {
                EmitConst(dst, ConvertConst(lit.Value, t), t);
                return;
            }
            int src = Any(e);
            EmitConvert(dst, src, et, t);
        }

        /// <summary>Evaluates e into dst. dst &lt; 0 discards the value (only for side-effect expressions).</summary>
        void Into(Expr e, int dst)
        {
            var type = Bind(e);
            switch (e)
            {
                case LitExpr lit:
                    if (dst >= 0) EmitConst(dst, lit.Value, type);
                    return;
                case NameExpr n:
                    if (dst >= 0) EmitMove(dst, n.Local!.Slot, type);
                    return;
                case MemberExpr me:
                    IntoMember(me, dst);
                    return;
                case CallExpr call:
                    EmitCall(call.Method!, call.Receiver, call.Args, call.Type == TVoid ? -1 : dst);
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
                {
                    int slot;
                    if (a.Target is IndexExpr tix) { AssignIndex(a, tix, dst); return; }
                    if (a.Target is NameExpr tn) slot = tn.Local!.Slot;
                    else if (!TryPlace(a.Target, out slot)) { AssignMember(a, (MemberExpr)a.Target, dst); return; }
                    var lt = a.Target.Type!;
                    if (a.Compound == null) IntoAs(a.Value, slot, lt);
                    else
                    {
                        var bt = a.Compound.Type!;
                        if (bt == lt) Binary(a.Compound, slot);
                        else
                        {
                            int tmp = Temp(bt);
                            Binary(a.Compound, tmp);
                            EmitConvert(slot, tmp, bt, lt);
                        }
                    }
                    if (dst >= 0) EmitMove(dst, slot, type);
                    return;
                }
                case CondExpr c:
                {
                    if (dst < 0) dst = Temp(type);
                    var els = new Label();
                    var end = new Label();
                    Jump(c.Cond, false, els);
                    IntoAs(c.Then, dst, type);
                    EmitJump(Op.Jmp, end);
                    Mark(els);
                    IntoAs(c.Else, dst, type);
                    Mark(end);
                    return;
                }
                case CastExpr ce:
                    if (dst < 0) dst = Temp(type);
                    IntoAs(ce.Operand, dst, ce.To);
                    return;
            }
            throw new InvalidOperationException(e.GetType().Name);
        }

        void Unary(UnaryExpr u, int dst)
        {
            var t = u.Type!;
            if (u.Op == "++" || u.Op == "--")
            {
                if (u.Operand is IndexExpr uix) { IncrementIndex(u, uix, dst); return; }
                TryPlace(u.Operand, out int place);
                int delta = u.Op == "++" ? 1 : -1;
                if (u.Postfix && dst >= 0) EmitMove(dst, place, t);
                Increment(place, t, delta);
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
                    Emit(KindOf(t) switch { Kind.I32 => Op.NegI32, Kind.I64 => Op.NegI64, Kind.F32 => Op.NegF32, _ => Op.NegF64 }, dst, s);
                    return;
                }
                case "~":
                {
                    int s = AnyAs(u.Operand, t);
                    Emit(t == TLong ? Op.NotI64 : Op.NotI32, dst, s);
                    return;
                }
            }
        }

        void Increment(int slot, Type t, int delta)
        {
            if (t == TInt || t == TChar)
            {
                if (delta == 1) { _lastInc = t == TInt ? _code.Count : -1; Emit(Op.IncI32, slot); }
                else Emit(Op.AddI32Imm, slot, slot, delta);
                if (t == TChar) Emit(Op.ToChar, slot, slot);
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

        static bool IsIntConst(Expr e, out int v)
        {
            if (e is LitExpr { Value: int i }) { v = i; return true; }
            v = 0;
            return false;
        }

        void Binary(BinaryExpr b, int dst)
        {
            var t = b.Type!;
            if (dst < 0) dst = Temp(t);
            var ot = b.OpType;
            if (b.OpMethod != null) { EmitCall(b.OpMethod, null, new[] { b.Left, b.Right }, dst); return; }
            if (ot == typeof(object)) { Emit(b.Op == "==" ? Op.RefEq : Op.RefNe, dst, Any(b.Left), Any(b.Right)); return; }
            switch (b.Op)
            {
                case "&&":
                case "||":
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
                case "<<":
                case ">>":
                {
                    if (ot == TInt && IsIntConst(b.Right, out int sh))
                    {
                        Emit(b.Op == "<<" ? Op.ShlI32Imm : Op.ShrI32Imm, dst, AnyAs(b.Left, ot), sh);
                        return;
                    }
                    int l = AnyAs(b.Left, ot), r = AnyAs(b.Right, TInt);
                    Emit(ArithOp(b.Op, KindOf(ot)), dst, l, r);
                    return;
                }
            }
            if (ot == TString)
            {
                int l = AnyAs(b.Left, TString), r = AnyAs(b.Right, TString);
                Emit(b.Op == "+" ? Op.Concat : b.Op == "==" ? Op.StrEq : Op.StrNe, dst, l, r);
                return;
            }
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
                Emit(ArithOp(b.Op, k), dst, l, r);
            }
        }

        /// <summary>Jumps to target when cond evaluates to `when`; otherwise falls through.</summary>
        void Jump(Expr cond, bool when, Label target)
        {
            if (Bind(cond) != TBool) throw new SlimCsException("condition must be bool", cond.Pos);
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
                case BinaryExpr b when KindOf(b.OpType) == Kind.I32 && b.OpType != TBool && IsCompare(b.Op):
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
                    int l = AnyAs(b.Left, b.OpType), r = AnyAs(b.Right, b.OpType);
                    EmitJump(CmpJump(op), target, l, r);
                    return;
                }
            }
            int s = Any(cond);
            EmitJump(when ? Op.JmpIf : Op.JmpIfNot, target, s);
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

        void Statement(Stmt s)
        {
            switch (s)
            {
                case BlockStmt b:
                {
                    int mark = PushScope();
                    foreach (var x in b.Body) Statement(x);
                    PopScope(mark);
                    return;
                }
                case EmptyStmt _:
                    return;
                case UsingStmt us:
                    _usings.Add(us.Namespace);
                    return;
                case ExprStmt es:
                    Bind(es.E);
                    if (es.E is AssignExpr || es.E is UnaryExpr { Op: "++" } || es.E is UnaryExpr { Op: "--" } || es.E is CallExpr) Into(es.E, -1);
                    else Any(es.E);
                    EndStatement();
                    return;
                case DeclStmt d:
                    if (d.DeclTypeName != null && d.DeclType == null) d.DeclType = ResolveTypeOrThrow(d.DeclTypeName, d.Pos);
                    foreach (var (name, init, pos) in d.Vars)
                    {
                        Type t;
                        if (d.DeclType == null)
                        {
                            if (init == null) throw new SlimCsException("implicitly-typed variable must be initialized", pos);
                            t = Bind(init);
                            if (t == TNull) throw new SlimCsException("cannot assign null to an implicitly-typed variable", pos);
                            if (t == TVoid || IsMarker(t)) throw new SlimCsException("cannot assign a void or non-value expression to a variable", pos);
                        }
                        else
                        {
                            t = d.DeclType;
                            if (init != null)
                            {
                                TargetLambda(init, t);
                                var it = Bind(init);
                                if (!ImplicitlyConvertible(it, t)) throw new SlimCsException($"cannot convert {Name(it)} to {Name(t)}", pos);
                            }
                        }
                        var local = Declare(name, t, pos);
                        if (init != null) IntoAs(init, local.Slot, t);
                        else EmitConst(local.Slot, IsRef(t) ? null : ConvertConstDefault(t), t);
                        EndStatement();
                    }
                    return;
                case IfStmt i:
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
                    return;
                }
                case WhileStmt w:
                {
                    var top = new Label();
                    var cont = new Label();
                    var brk = new Label();
                    if (!w.DoWhile) { Jump(w.Cond, false, brk); EndStatement(); } // rotated loop: test once at entry
                    Mark(top);
                    _loops.Add((brk, cont, _fins.Count));
                    Scoped(w.Body);
                    _loops.RemoveAt(_loops.Count - 1);
                    Mark(cont);
                    Jump(w.Cond, true, top);
                    EndStatement();
                    Mark(brk);
                    return;
                }
                case ForStmt f:
                {
                    int mark = PushScope();
                    foreach (var x in f.Init) Statement(x);
                    var top = new Label();
                    var cont = new Label();
                    var brk = new Label();
                    if (f.Cond != null) { Jump(f.Cond, false, brk); EndStatement(); } // rotated loop
                    Mark(top);
                    _loops.Add((brk, cont, _fins.Count));
                    Scoped(f.Body);
                    _loops.RemoveAt(_loops.Count - 1);
                    Mark(cont);
                    foreach (var it in f.Iter)
                    {
                        Statement(new ExprStmt { Pos = it.Pos, E = it });
                    }
                    if (f.Cond != null) Jump(f.Cond, true, top);
                    else EmitJump(Op.Jmp, top);
                    EndStatement();
                    Mark(brk);
                    PopScope(mark);
                    return;
                }
                case TryStmt ts:
                    Try(ts);
                    return;
                case ThrowStmt th:
                    if (th.Value == null)
                    {
                        if (_catchEx.Count == 0) throw new SlimCsException("'throw;' is only allowed in a catch block", th.Pos);
                        Emit(Op.Rethrow, _catchEx[_catchEx.Count - 1]);
                    }
                    else
                    {
                        var tt = Bind(th.Value);
                        if (!typeof(Exception).IsAssignableFrom(tt) && tt != TNull) throw new SlimCsException($"cannot throw {Name(tt)}", th.Pos);
                        Emit(Op.Throw, Any(th.Value));
                        _ehOps = true;
                    }
                    EndStatement();
                    return;
                case ForeachStmt fe:
                    Foreach(fe);
                    return;
                case BreakStmt br:
                    if (_loops.Count == 0) throw new SlimCsException("break outside of loop", br.Pos);
                    LeaveFinallies(_loops[_loops.Count - 1].Fin);
                    EmitJump(Op.Jmp, _loops[_loops.Count - 1].Break);
                    return;
                case ContinueStmt co:
                    if (_loops.Count == 0) throw new SlimCsException("continue outside of loop", co.Pos);
                    LeaveFinallies(_loops[_loops.Count - 1].Fin);
                    EmitJump(Op.Jmp, _loops[_loops.Count - 1].Continue);
                    return;
                case ReturnStmt r:
                    if (r.Value == null)
                    {
                        if (_result != null && !_void) throw new SlimCsException("a return value is required", r.Pos);
                        _sawVoidReturn = true;
                    }
                    else
                    {
                        if (_void) throw new SlimCsException("cannot return a value from an action", r.Pos);
                        if (_sawVoidReturn) throw new SlimCsException("a return value is required", r.Pos);
                        ReturnValue(r.Value);
                    }
                    LeaveFinallies(0);
                    EmitJump(Op.Jmp, _end);
                    EndStatement();
                    return;
            }
            throw new InvalidOperationException(s.GetType().Name);
        }

        static object ConvertConstDefault(Type t) =>
            t == TBool ? (object)false : t == TChar ? '\0' : ConvertConst(0, t);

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
            if (t == TVoid && _result == null) { Into(e, -1); return; }
            if (t == TVoid || IsMarker(t)) throw new SlimCsException("expression has no value", e.Pos);
            if (_result == null && SlotBytes(t) > _resBytes) throw new SlimCsException($"result struct '{t.Name}' is too large for Run()", e.Pos);
            if (_result == null) _result = t;
            if (!ImplicitlyConvertible(t, _result)) throw new SlimCsException($"cannot convert {Name(t)} to {Name(_result)}", e.Pos);
            IntoAs(e, IsRef(_result) ? _resRef : _resVal, _result);
        }

        int PushScope() => _scopeNames.Count;

        void PopScope(int mark)
        {
            for (int i = _scopeNames.Count - 1; i >= mark; i--)
            {
                var l = _locals[_scopeNames[i]];
                _locals.Remove(l.Name);
                if (IsRef(l.Type)) _localRef--; else _localVal -= l.Size;
            }
            _scopeNames.RemoveRange(mark, _scopeNames.Count - mark);
            EndStatement();
        }
    }
}
