using System.Collections.Generic;
using System;
using System.Linq;
using System.Reflection;

namespace SlimCs
{
    /// <summary>Arrays (creation, element access, Length), indexers and foreach.</summary>
    internal sealed partial class Compiler
    {
        int _hidden; // counter for compiler-generated locals ("$c0", "$i0", ...)

        // ---------------- binding ----------------

        Type BindIndex(IndexExpr ix)
        {
            if (ix.Target is MemberExpr { Name: "Span" } msp && ix.Args.Count == 1 && Bind(msp.Target) is { IsGenericType: true } mt
                && (mt.GetGenericTypeDefinition() == typeof(Memory<>) || mt.GetGenericTypeDefinition() == typeof(ReadOnlyMemory<>)))
            {
                // m.Span[i] of a Memory<T>: ScriptRanges.At(m, i) (a Span cannot be a value here; reading only)
                ix.ScriptGet = new CallExpr { Pos = ix.Pos, Callee = new MemberExpr { Pos = ix.Pos, Target = new NameExpr { Pos = ix.Pos, Name = "SlimCs.ScriptRanges" }, Name = "At" }, Args = { msp.Target, ix.Args[0] } };
                return ix.Type = Bind(ix.ScriptGet);
            }
            var tt = Bind(ix.Target);
            if (tt == typeof(ReadOnlyMemory<char>) && ix.Args.Count == 1)
            {
                // s[i] of a ReadOnlySpan<char> (a ReadOnlyMemory<char>): ScriptRanges.At(s, i)
                ix.ScriptGet = new CallExpr { Pos = ix.Pos, Callee = new MemberExpr { Pos = ix.Pos, Target = new NameExpr { Pos = ix.Pos, Name = "SlimCs.ScriptRanges" }, Name = "At" } };
                ix.ScriptGet.Args.Add(ix.Target); ix.ScriptGet.Args.Add(ix.Args[0]);
                return ix.Type = Bind(ix.ScriptGet);
            }
            if (tt is ScriptClassType ist && (ist.Class.MethodOwner("get_Item") ?? ist.Class.MethodOwner("set_Item")) is ScriptType iown)
            {
                // a script indexer: get_Item(target, args) (a setter-only one: the type of set_Item's value)
                ix.ScriptGet = new CallExpr { Pos = ix.Pos, Callee = new MemberExpr { Pos = ix.Pos, Target = ix.Target, Name = "get_Item" } };
                ix.ScriptGet.Args.AddRange(ix.Args);
                if (ist.Class.MethodOwner("get_Item") == null) throw new SlimCsException("この インデクサには get がありません", ix.Pos);
                return ix.Type = Bind(ix.ScriptGet);
            }
            if (tt is ScriptClassType rst && RelayMember(rst, "Item") is string rf)
            {
                // x[i] of a class deriving from a host collection: its relay's indexer (the relay is the same object to the host)
                ix.Target = new MemberExpr { Pos = ix.Pos, Target = ix.Target, Name = rf };
                tt = Bind(ix.Target);
            }
            if (tt.IsArray)
            {
                if (tt.GetArrayRank() != 1 || ix.Args.Count != 1) throw new SlimCsException("配列は 1 次元だけです", ix.Pos);
                var e = tt.GetElementType()!;
                if (!IsSupported(e)) throw new SlimCsException($"配列の要素の型 '{e}' は使えません", ix.Pos);
                var it = Bind(ix.Args[0]);
                if (!ImplicitlyConvertible(it, TInt))
                {
                    if (!IsIntegral(it)) throw new SlimCsException($"{Name(it)} は添字にできません (int が必要です)", ix.Args[0].Pos);
                    Undo(UndoKind.ListItem, ix.Args, ix.Args[0]);
                    ix.Args[0] = new CastExpr { Pos = ix.Args[0].Pos, To = TInt, Operand = ix.Args[0], Type = TInt }; // uint / long / ulong
                }
                ix.Elem = e;
                return ix.Type = e;
            }
            if (IsMarker(tt) || tt == TNull || !(IsRef(tt) || IsStruct(tt))) throw new SlimCsException($"{Name(tt)} に添字は使えません", ix.Pos);
            // (loops, not LINQ: a lambda capturing ix made its closure on every BindIndex, arrays included)
            var props = new List<PropertyInfo>();
            var getters = new List<MethodInfo>();
            foreach (var p in tt.GetProperties(BindingFlags.Public | BindingFlags.Instance))
                if (p.GetIndexParameters().Length == ix.Args.Count && p.GetGetMethod(true) is MethodInfo g) { props.Add(p); getters.Add(g); }
            var getter = PickOverload<MethodInfo>(getters, ix.Args)
                ?? throw new SlimCsException($"'{tt.Name}' に、この引数に合う添字がありません", ix.Pos);
            if (!IsSupported(getter.ReturnType)) throw new SlimCsException($"添字の型 '{getter.ReturnType}' は使えません", ix.Pos);
            ix.Indexer = props[getters.IndexOf(getter)];
            return ix.Type = Unerase(getter.ReturnType, tt, getter);
        }

        Type BindNewArray(NewArrayExpr na)
        {
            Type e;
            if (na.Elem != null) e = na.Elem; // made by the compiler (a params array)
            else if (na.ElemTypeName.Length > 0 && na.ElemTypeName[0] != '[') e = ResolveTypeOrThrow(na.ElemTypeName, na.Pos);
            else
            {
                // new[] { ... }: the type every element converts to
                Type? best = null;
                foreach (var x in na.Init ?? throw new SlimCsException("配列には長さか初期化子が必要です", na.Pos))
                {
                    var xt = Bind(x);
                    if (xt == TVoid || IsMarker(xt)) throw new SlimCsException("値のない式です", x.Pos);
                    if (best == null || best == TNull || (ImplicitlyConvertible(best, xt) && !ImplicitlyConvertible(xt, best))) best = xt;
                }
                if (best == null || best == TNull) throw new SlimCsException("配列の要素の型が決まりません", na.Pos);
                e = best;
                for (int k = 0; k < na.ElemTypeName.Length; k += 2) e = e.MakeArrayType();
            }
            if (na.Size != null && !ImplicitlyConvertible(Bind(na.Size), TInt) && !(Bind(na.Size) is var szt && (szt == TLong || szt == TUInt || szt == TULong))) throw new SlimCsException("配列の長さは int でなければなりません", na.Size.Pos);
            if (na.Size is LitExpr { Value: int n } && na.Init != null && n != na.Init.Count)
                throw new SlimCsException($"配列の長さ {n} と要素の数 {na.Init.Count} が違います", na.Pos);
            if (na.Init != null)
                foreach (var x in na.Init)
                {
                    var xt = Bind(x);
                    if (!ImplicitlyConvertible(xt, e) && !ConstFits(x, e)) throw new SlimCsException($"{Name(xt)} を {Name(e)} 型の配列の要素にできません", x.Pos);
                }
            na.Elem = e;
            return na.Type = e.MakeArrayType();
        }

        // ---------------- element ops ----------------

        static (int Ld, int St) ElemOps(Type e)
        {
            if (e is ScriptClassType { Class: { Value: { IsPrimitive: true } pv } }) return ElemOps(pv); // a value struct in a byte[] / ushort[] / int[] / long[]
            if (IsBoxed(e)) return (Op.LdElemBox, Op.StElemBox); // a real T[]: not an object[]
            if (IsRef(e)) return (Op.LdElemRef, Op.StElemRef);
            if (IsStruct(e)) return (Op.LdElemS, Op.StElemS);
            int nb = NarrowBytes(e);
            if (nb == 1) return (Op.LdElemU8, Op.StElemU8);
            if (nb == 2) return (Op.LdElemU16, Op.StElemU16);
            return Is32(e) ? (Op.LdElem4, Op.StElem4) : (Op.LdElem8, Op.StElem8);
        }

        void EmitElem(int op, int a, int b, int c, Type e, int off = 0)
        {
            if (off != 0) op += Op.LdElem4I - Op.LdElem4; // the index + immediate variant
            _code.Add(ExtOp(op)); _code.Add(a); _code.Add(b); _code.Add(c);
            if (off != 0) _code.Add(off);
            if (op == Op.LdElemS || op == Op.StElemS) _code.Add(SlimBindings.SizeOf(e));
            _lastInc = _lastMov = -1;
        }

        /// <summary>Array and index slots of ix (evaluated once; reused by compound assignment / ++).</summary>
        /// <summary>a[p++] / a[p--] of an int local: the element op reads p, then p steps (no copy of the old p).
        /// The caller emits the step (FlushIndexStep) right after the element op. -1: none.</summary>
        int _indexStep = -1, _indexStepBy;

        bool DeferStep(Expr index, int dst)
        {
            if (index is UnaryExpr { Postfix: true, Op: "++" or "--", Operand: NameExpr { Local: { ReadOnly: false, Global: null } l } } u && l.Type == TInt && l.Slot != dst)
            {
                _indexStep = l.Slot; _indexStepBy = u.Op == "++" ? 1 : -1;
                return true;
            }
            return false;
        }

        void FlushIndexStep()
        {
            if (_indexStep < 0) return;
            Increment(_indexStep, TInt, _indexStepBy);
            _indexStep = -1;
        }

        /// <summary>e reads no variable named name and has no effects (so p++ may step after e runs).</summary>
        static bool ReadsNot(Expr e, string name) => e switch
        {
            LitExpr => true,
            NameExpr n => n.Name != name,
            CastExpr c => ReadsNot(c.Operand, name),
            BinaryExpr b => b.OpMethod == null && ReadsNot(b.Left, name) && ReadsNot(b.Right, name),
            UnaryExpr u => !(u.Op == "++" || u.Op == "--") && u.OpMethod == null && ReadsNot(u.Operand, name),
            IndexExpr x => x.Elem != null && ReadsNot(x.Target, name) && x.Args.TrueForAll(a => ReadsNot(a, name)),
            _ => false,
        };

        (int Arr, int Idx) ArrIdx(IndexExpr ix, int deferDst = int.MinValue)
        {
            if (ix.CachedArr >= 0) return (ix.CachedArr, ix.CachedIdx);
            int arr = Any(ix.Target);
            ix.Off = 0;
            if (deferDst != int.MinValue && !IsStruct(ix.Elem!) && !IsBoxed(ix.Elem!) && DeferStep(ix.Args[0], deferDst))
                return (arr, _indexStep);
            // a[i + 3] / a[3 + i] / a[i - 3]: the constant goes into the element instruction
            if (!IsStruct(ix.Elem!) && !IsBoxed(ix.Elem!) && ix.Args[0] is BinaryExpr { OpMethod: null } b && b.OpType == TInt && (b.Op == "+" || b.Op == "-"))
            {
                if (IsIntConst(b.Right, out int imm) && Bind(b.Left) == TInt && imm != int.MinValue)
                {
                    ix.Off = b.Op == "+" ? imm : -imm;
                    return (arr, Any(b.Left));
                }
                if (b.Op == "+" && IsIntConst(b.Left, out imm) && Bind(b.Right) == TInt)
                {
                    ix.Off = imm;
                    return (arr, Any(b.Right));
                }
            }
            // a[(int)j] with a long j: the element instructions read the index slot's low 32 bits (little-endian), the cast's result
            if (ix.Args[0] is CastExpr ic && Bind(ic) == TInt && (Bind(ic.Operand) == TLong || ic.Operand.Type == typeof(ulong)))
                return (arr, Any(ic.Operand));
            int idx = AnyAs(ix.Args[0], TInt);
            return (arr, idx);
        }

        void IntoIndex(IndexExpr ix, int dst)
        {
            if (ix.ScriptGet != null) { Into(ix.ScriptGet, dst); return; }
            var t = ix.Type!;
            if (dst < 0) dst = Temp(t);
            // o.A[o.O + x] (A a byte[] and O an int, inline fields of one script object; x without effects): one op
            if (ix.Elem == TByte && ix.Target is MemberExpr { M: { Kind: MemberKind.ScriptField, SField: { IsRef: true, Inline: true } af }, Target: NameExpr an } && an.Local != null
                && ix.Args[0] is BinaryExpr { Op: "+", OpMethod: null, Lifted: null } ab && ab.OpType == TInt)
                foreach (var (fe, other) in new[] { (ab.Left, ab.Right), (ab.Right, ab.Left) })
                    if (fe is MemberExpr { M: { Kind: MemberKind.ScriptField, SField: { IsRef: false, Inline: true } of }, Target: NameExpr on } && on.Name == an.Name && of.Type == TInt
                        && Bind(other) == TInt && NoEffects(other))
                    {
                        int obj = Any(an), xo = AnyAs(other, TInt);
                        _code.Add(Op.LdOFElemU8); _code.Add(dst); _code.Add(obj); _code.Add(af.Offset); _code.Add(of.Offset); _code.Add(xo); _lastInc = _lastMov = -1;
                        return;
                    }
            if (ix.Elem != null)
            {
                var (arr, idx) = ArrIdx(ix, dst);
                EmitElem(ElemOps(t).Ld, dst, arr, idx, t, ix.Off);
                FlushIndexStep();
                return;
            }
            if (ix.Target.Type == TString) { Emit(Op.LdChar, dst, Any(ix.Target), AnyAs(ix.Args[0], TInt)); return; }
            EmitCall(ix.Indexer!.GetGetMethod(true)!, ix.Target, ix.Args, dst);
        }

        void StoreIndex(IndexExpr ix, int arr, int idx, int src)
        {
            if (ix.Elem != null) { EmitElem(ElemOps(ix.Type!).St, arr, idx, src, ix.Type!, ix.Off); return; }
            var setter = ix.Indexer!.GetSetMethod(true) ?? throw new SlimCsException("この添字には代入できません (set がありません)", ix.Pos);
            var ps = Params(setter);
            var ops = new int[ps.Length];
            for (int i = 0; i < ix.Args.Count; i++) ops[i] = AnyAs(ix.Args[i], ps[i].ParameterType);
            ops[ps.Length - 1] = src;
            EmitCallRaw(setter, ix.Target, ops, -1);
        }

        /// <summary>
        /// The value to store into an array element of type e. A narrow element keeps only its low bits, so the cast in
        /// `bytes[i] = (byte)n` needs no instruction: the int itself is stored.
        /// </summary>
        int AnyForStore(Expr value, Type e)
        {
            if (NarrowBytes(e) > 0 && e != TBool && value is CastExpr ce && Bind(value) == e)
            {
                int n = Num(Bind(ce.Operand));
                if (n >= 1 && n <= 7) return Any(ce.Operand);
            }
            return AnyAs(value, e);
        }

        /// <summary>
        /// e cannot write memory or run user/host code (literals, locals, arithmetic without user operators or integer
        /// division, array element reads), so it may be evaluated before the element it is combined with is read.
        /// </summary>
        bool NoEffects(Expr e)
        {
            Bind(e);
            switch (e)
            {
                case LitExpr: return true;
                case NameExpr n: return n.Local != null;
                case UnaryExpr { OpMethod: null, Compound: null, Op: "-" } u: return NoEffects(u.Operand);
                case BinaryExpr { OpMethod: null, Lifted: null } b:
                    if (b.Op == "&&" || b.Op == "||" || b.Op == "??") return false;
                    if ((b.Op == "/" || b.Op == "%") && !(b.OpType == TFloat || b.OpType == TDouble)) return false;
                    return IsNumeric(b.OpType) && NoEffects(b.Left) && NoEffects(b.Right);
                case IndexExpr ix: return ix.Elem != null && NoEffects(ix.Target) && NoEffects(ix.Args[0]);
                case CastExpr c: return IsNumeric(c.To) && IsNumeric(Bind(c.Operand)) && NoEffects(c.Operand);
                default: return false;
            }
        }

        void AssignIndex(AssignExpr a, IndexExpr ix, int dst)
        {
            var et = ix.Type!;
            int arr = -1, idx = -1;
            bool step = a.Compound == null && dst < 0 && ix.Elem != null && !(a.Value is IndexExpr) && ix.Args[0] is UnaryExpr { Operand: NameExpr pn } && ReadsNot(a.Value, pn.Name) && ReadsNot(ix.Target, pn.Name);
            if (ix.Elem != null) { (arr, idx) = step ? ArrIdx(ix, -1) : ArrIdx(ix); ix.CachedArr = arr; ix.CachedIdx = idx; }
            int pendingStep = _indexStep, pendingBy = _indexStepBy; _indexStep = -1; // the value may index arrays too
            if (a.Compound is { OpMethod: null, Lifted: null, Checked: false } cb && dst < 0 && ix.Elem != null && ix.Off == 0 && cb.Type == et && cb.OpType == et
                && (cb.Op == "+" || cb.Op == "-") && (et == TInt || et == TFloat || et == TDouble) && NoEffects(cb.Right))
            {
                // a[i] += v / a[i] -= x*y: one checked read-modify-write of the element
                bool add = cb.Op == "+";
                int k = et == TInt ? 0 : et == TFloat ? 1 : 2;
                if (k > 0 && IsPlainMul(cb.Right, et, out var m))
                {
                    int x = AnyAs(m.Left, et), y = AnyAs(m.Right, et);
                    int op = k == 1 ? (add ? Op.ElemMulAddF32 : Op.ElemMulSubF32) : (add ? Op.ElemMulAddF64 : Op.ElemMulSubF64);
                    _code.Add(op); _code.Add(arr); _code.Add(idx); _code.Add(x); _code.Add(y);
                }
                else
                {
                    int v = AnyAs(cb.Right, et);
                    int op = k == 0 ? (add ? Op.ElemAddI32 : Op.ElemSubI32) : k == 1 ? (add ? Op.ElemAddF32 : Op.ElemSubF32) : (add ? Op.ElemAddF64 : Op.ElemSubF64);
                    _code.Add(op); _code.Add(arr); _code.Add(idx); _code.Add(v);
                }
                _lastInc = _lastMov = -1;
                ix.CachedArr = ix.CachedIdx = -1;
                return;
            }
            if (a.Compound == null && dst < 0 && ix.Elem != null && ix.Off == 0 && a.Value is IndexExpr vx && vx.Elem != null && Bind(vx) == et)
            {
                var (ld, st) = ElemOps(et);
                if (st == Op.StElem4 || st == Op.StElem8)
                {
                    var (sa, si) = ArrIdx(vx);
                    if (vx.Off == 0)
                    {
                        // a[i] = b[j]: one checked element copy
                        _code.Add(st == Op.StElem4 ? Op.CpElem4 : Op.CpElem8); _code.Add(arr); _code.Add(idx); _code.Add(sa); _code.Add(si);
                        _lastInc = _lastMov = -1;
                        ix.CachedArr = ix.CachedIdx = -1;
                        return;
                    }
                    int v = Temp(et);
                    EmitElem(ld, v, sa, si, et, vx.Off);
                    StoreIndex(ix, arr, idx, v);
                    ix.CachedArr = ix.CachedIdx = -1;
                    return;
                }
            }
            int src;
            if (a.Compound == null) src = ix.Elem != null ? AnyForStore(a.Value, et) : AnyAs(a.Value, et);
            else
            {
                var bt = a.Compound.Type!;
                int tmp = Temp(bt);
                Binary(a.Compound, tmp);
                if (bt == et) src = tmp;
                else { src = Temp(et); CompoundConvert(a.Compound, src, tmp, et); }
            }
            StoreIndex(ix, arr, idx, src);
            if (pendingStep >= 0) Increment(pendingStep, TInt, pendingBy);
            ix.CachedArr = ix.CachedIdx = -1;
            if (dst >= 0) EmitMove(dst, src, et);
        }

        void IncrementIndex(UnaryExpr u, IndexExpr ix, int dst)
        {
            var t = u.Type!;
            int arr = -1, idx = -1;
            if (ix.Elem != null) { (arr, idx) = ArrIdx(ix); ix.CachedArr = arr; ix.CachedIdx = idx; }
            int tmp = Temp(t);
            IntoIndex(ix, tmp);
            if (u.Postfix && dst >= 0) EmitMove(dst, tmp, t);
            Increment(tmp, t, u.Op == "++" ? 1 : -1, u.Checked);
            StoreIndex(ix, arr, idx, tmp);
            ix.CachedArr = ix.CachedIdx = -1;
            if (!u.Postfix && dst >= 0) EmitMove(dst, tmp, t);
        }

        void IntoNewArray(NewArrayExpr na, int dst)
        {
            if (dst < 0) dst = Temp(na.Type!);
            var e = na.Elem!;
            int size = na.Size != null ? AnyAs(na.Size, TInt) : ConstSlot(na.Init!.Count);
            Emit(Op.NewArr, dst, PoolIndex(ScriptTypes.Erase(e)), size);
            if (na.Init == null && e is ScriptClassType { Class: { IsStruct: true, Value: null } } se) { Emit(Op.FillS, dst, PoolIndex(se.Class)); return; }
            if (na.Init == null) return;
            var st = ElemOps(e).St;
            for (int i = 0; i < na.Init.Count; i++)
            {
                int v = AnyAs(na.Init[i], e);
                EmitElem(st, dst, ConstSlot(i), v, e);
            }
        }

        // ---------------- foreach ----------------

        /// <summary>
        /// foreach over arrays, strings and Count/Length + int-indexer types (List&lt;T&gt;...), compiled as an index loop
        /// (no enumerator, no allocation; the length is read once).
        /// </summary>
        void Foreach(ForeachStmt fe)
        {
            int mark = PushScope();
            var ct = Bind(fe.Coll);
            if (ct == TNull || IsMarker(ct) || ct == TVoid) throw new SlimCsException($"{Name(ct)} は foreach できません", fe.Coll.Pos);
            int n = _hidden++;
            var coll = Declare("$c" + n, ct, fe.Pos);
            IntoAs(fe.Coll, coll.Slot, ct);
            EndStatement();
            var collName = new NameExpr { Pos = fe.Pos, Name = coll.Name };
            string lenName = ct.IsArray ? "Length"
                : ct.GetProperty("Count", BindingFlags.Public | BindingFlags.Instance) is PropertyInfo cp && cp.PropertyType == TInt && cp.GetIndexParameters().Length == 0 ? "Count"
                : "Length";
            var lenExpr = new MemberExpr { Pos = fe.Pos, Target = collName, Name = lenName };
            Type lt;
            try { lt = Bind(lenExpr); } catch (SlimCsException) { lt = TVoid; }
            if (lt != TInt || !(ct.IsArray || HasIntIndexer(ct)) || (!ct.IsArray && ct != TString && FastEnumerable(ct) != null))
            {
                // IEnumerable<T>: its enumerator, like C# (List<T>: 9.7 vs 15.8 ns per element by Count / indexer calls on CoreCLR,
                // and a change of the list while it runs throws as in C#); arrays and strings keep the index loop
                ForeachEnumerator(fe, coll, mark);
                return;
            }
            var i = Declare("$i" + n, TInt, fe.Pos);
            var len = Declare("$n" + n, TInt, fe.Pos);
            EmitConst(i.Slot, 0, TInt);
            Into(lenExpr, len.Slot);
            EndStatement();

            var elem = new IndexExpr { Pos = fe.Pos, Target = new NameExpr { Pos = fe.Pos, Name = coll.Name }, Args = { new NameExpr { Pos = fe.Pos, Name = i.Name } } };
            var et = Bind(elem);
            Type vt = fe.DeclType ?? (fe.DeclTypeName != null ? ResolveTypeOrThrow(fe.DeclTypeName, fe.Pos) : et);
            bool castRef = IsRef(et) && IsRef(vt) && !vt.IsAssignableFrom(et); // e.g. foreach (string s in arrayList)
            if (!castRef && !ExplicitlyConvertible(et, vt)) throw new SlimCsException($"{Name(et)} を {Name(vt)} の変数に入れられません (暗黙の変換がありません)", fe.Pos);

            var top = new Label();
            var cont = new Label();
            var brk = new Label();
            EmitJump(Op.JGeI32, brk, i.Slot, len.Slot);
            Mark(top);
            Step(fe.Pos);
            var feenv = BeginInstance(fe.Body); // one scope instance per iteration, the loop variable in it (CompilerClosures)
            int inner = PushScope();
            var v = Declare(fe.Name, vt, fe.Pos);
            v.Enum ??= EnumTag(fe.DeclTypeName) ?? (fe.DeclTypeName == null ? EnumOf(elem) : null); // (var: the element's, Bind)
            if (castRef) Emit(Op.CastRef, v.Slot, Any(elem), PoolIndex(vt));
            else IntoAs(elem, v.Slot, vt);
            EndStatement();
            _loops.Add((brk, cont, _fins.Count));
            Statement(fe.Body);
            _loops.RemoveAt(_loops.Count - 1);
            PopScope(inner);
            EndInstance();
            Mark(cont);
            Increment(i.Slot, TInt, 1);
            EmitJump(Op.JLtI32, top, i.Slot, len.Slot); // fused into IncJLtI32
            EndStatement();
            Mark(brk);
            CloseAfterLoop(feenv);
            PopScope(mark);
        }

        /// <summary>
        /// x (a type erased from one of sg's arguments: ScriptObject, KeyValuePair&lt;int, ScriptObject&gt;) with the script type
        /// back where a single script argument of sg erases to it (Dictionary&lt;int, C&gt;: the pairs' Value is a C).
        /// </summary>
        static Type UneraseBy(Type x, ScriptGenericType sg)
        {
            Type? only = null;
            foreach (var a in sg.Args)
                if (!ReferenceEquals(a, x) && ScriptTypes.Erase(a) == x)
                {
                    if (only != null && !ReferenceEquals(only, a)) return x; // two script types erase to it: unknown which
                    only = a;
                }
            if (only != null) return only;
            if (x.IsConstructedGenericType && !(x is ScriptGenericType))
            {
                var xa = x.GetGenericArguments();
                var mapped = new Type[xa.Length];
                bool any = false;
                for (int i = 0; i < xa.Length; i++) { mapped[i] = UneraseBy(xa[i], sg); any |= !ReferenceEquals(mapped[i], xa[i]); }
                if (any) return ScriptGenericType.Of(x, mapped);
            }
            return x;
        }

        static bool HasIntIndexer(Type t)
        {
            if (t == typeof(ReadOnlyMemory<char>)) return true; // a ReadOnlySpan<char>: s[i] (BindIndex)
            // a dictionary keyed by int has Count and this[int] too, but its elements are the pairs
            if (typeof(System.Collections.IDictionary).IsAssignableFrom(t)) return false;
            foreach (var i in t.GetInterfaces())
                if (i.IsGenericType && (i.GetGenericTypeDefinition() == typeof(IDictionary<,>) || i.GetGenericTypeDefinition() == typeof(IReadOnlyDictionary<,>))) return false;
            foreach (var p in t.GetProperties(BindingFlags.Public | BindingFlags.Instance))
            {
                var ip = p.GetIndexParameters();
                if (ip.Length == 1 && ip[0].ParameterType == TInt && p.GetGetMethod(true) != null) return true;
            }
            return false;
        }

        /// <summary>
        /// C# foreach pattern (duck typed, like the C# compiler): e = coll.GetEnumerator(); while (e.MoveNext()) { x = e.Current; ... }
        /// then e.Dispose() when the enumerator is IDisposable (not on exceptions). Struct enumerators that cannot live in
        /// a frame slot (they hold references) fall back to IEnumerable&lt;T&gt; / IEnumerable (boxed enumerator).
        /// </summary>
        void ForeachEnumerator(ForeachStmt fe, Local coll, int mark)
        {
            var ct = ScriptTypes.Erase(coll.Type); // (List<Enemy>: its runtime List<ScriptObject>; the element type is mapped back in ForeachFast)
            if (!ct.IsValueType && FastEnumerable(ct) is Type elemT) { ForeachFast(fe, coll, mark, elemT); return; }
            var getEnum = ct.GetMethod("GetEnumerator", BindingFlags.Public | BindingFlags.Instance, null, Type.EmptyTypes, null);
            Type? et = getEnum?.ReturnType;
            if (getEnum == null || !IsSupported(et!) || !HasEnumeratorShape(et!))
            {
                // interface implementations (explicit ones included)
                getEnum = null;
                foreach (var it in SelfAndInterfaces(ct))
                    if (it.IsGenericType && it.GetGenericTypeDefinition() == typeof(System.Collections.Generic.IEnumerable<>)) { getEnum = it.GetMethod("GetEnumerator"); break; }
                if (getEnum == null && typeof(System.Collections.IEnumerable).IsAssignableFrom(ct)) getEnum = typeof(System.Collections.IEnumerable).GetMethod("GetEnumerator");
                if (getEnum == null) throw new SlimCsException($"'{ct.Name}' は foreach できません (配列でも、Count / Length と int の添字を持つ型でも、GetEnumerator() を持つ型でもありません)", fe.Coll.Pos);
                et = getEnum.ReturnType;
            }
            int n = _hidden++;
            var e = Declare("$e" + n, et!, fe.Pos);
            EmitCall(getEnum, new NameExpr { Pos = fe.Pos, Name = coll.Name }, Array.Empty<Expr>(), e.Slot);
            EndStatement();
            int loopStart = _code.Count;

            Expr EnumName() => new NameExpr { Pos = fe.Pos, Name = e.Name };
            Expr MoveNext() => new CallExpr { Pos = fe.Pos, Callee = new MemberExpr { Pos = fe.Pos, Target = EnumName(), Name = "MoveNext" } };
            var current = new MemberExpr { Pos = fe.Pos, Target = EnumName(), Name = "Current" };
            var ct2 = coll.Type is ScriptGenericType csg ? UneraseBy(Bind(current), csg) : Bind(current);
            if (Bind(MoveNext()) != TBool) throw new SlimCsException($"'{et!.Name}.MoveNext()' は bool を返さなければなりません", fe.Coll.Pos);
            Type vt = fe.DeclType ?? (fe.DeclTypeName != null ? ResolveTypeOrThrow(fe.DeclTypeName, fe.Pos) : ct2);
            if (!ExplicitlyConvertible(ct2, vt) && !(IsRef(ct2) && IsRef(vt))) throw new SlimCsException($"{Name(ct2)} を {Name(vt)} の変数に入れられません (暗黙の変換がありません)", fe.Pos);

            var top = new Label();
            var cont = new Label();
            var brk = new Label();
            Jump(MoveNext(), false, brk); // rotated loop
            EndStatement();
            Mark(top);
            Step(fe.Pos);
            var feenv = BeginInstance(fe.Body); // one scope instance per iteration, the loop variable in it (CompilerClosures)
            int inner = PushScope();
            var v = Declare(fe.Name, vt, fe.Pos);
            v.Enum ??= EnumTag(fe.DeclTypeName); // (var: the element type, a ScriptEnumType, gave it in Declare)
            if (IsRef(ct2) && IsRef(vt) && !vt.IsAssignableFrom(ct2)) Emit(Op.CastRef, v.Slot, Any(current), PoolIndex(vt)); // object Current -> typed variable (checked, like C#)
            else IntoAs(current, v.Slot, vt);
            EndStatement();
            _loops.Add((brk, cont, _fins.Count));
            _enums.Add((e, _lamDepth));
            Statement(fe.Body);
            _enums.RemoveAt(_enums.Count - 1);
            _loops.RemoveAt(_loops.Count - 1);
            PopScope(inner);
            EndInstance();
            Mark(cont);
            Jump(MoveNext(), true, top);
            EndStatement();
            Mark(brk);
            CloseAfterLoop(feenv);
            if (Disposable(et!)) _enumLoops.Add(new EnumLoop { Owner = _owner, Start = loopStart, End = _code.Count, Slot = e.Slot, Adapter = -1, Guard = et! });
            DisposeEnumerator(e);
            EndStatement();
            PopScope(mark);
        }

        /// <summary>T of the IEnumerable&lt;T&gt; ct implements, when its values fit a slot as they are (not Nullable).</summary>
        Type? FastEnumerable(Type ct)
        {
            foreach (var it in SelfAndInterfaces(ct))
                if (it.IsGenericType && it.GetGenericTypeDefinition() == typeof(IEnumerable<>))
                {
                    var t = it.GetGenericArguments()[0];
                    return IsSupported(t) && !IsNullable(t) && !t.IsPointer ? t : null;
                }
            return null;
        }

        /// <summary>
        /// foreach over IEnumerable&lt;T&gt;: e = ((IEnumerable&lt;T&gt;)coll).GetEnumerator() (a struct enumerator is boxed once);
        /// EnumMove / EnumMoveJ call MoveNext through the interface, EnumCur writes Current with a typed reader.
        /// </summary>
        void ForeachFast(ForeachStmt fe, Local coll, int mark, Type t)
        {
            // the collection's public GetEnumerator() when it returns a struct IEnumerator<T> (as C# does), else the interface
            var ct = ScriptTypes.Erase(coll.Type);
            // List<Enemy>: the variable is an Enemy (the same value as the erased element)
            var st = coll.Type is ScriptGenericType sgt ? UneraseBy(t, sgt) : t;
            var ge = ct.GetMethod("GetEnumerator", BindingFlags.Public | BindingFlags.Instance, null, Type.EmptyTypes, null);
            object adapter;
            if (ge != null && ge.ReturnType.IsValueType && typeof(IEnumerator<>).MakeGenericType(t).IsAssignableFrom(ge.ReturnType)
                && SlimBindings.UseStructEnumerators)
            {
                var begin = typeof(EnumBegin<,>).MakeGenericType(ct, ge.ReturnType).GetMethod("Make")!.Invoke(null, new object[] { ge })!;
                var se = typeof(StructEnum<,>).MakeGenericType(ge.ReturnType, t);
                var plain = (EnumAdapter)Activator.CreateInstance(se, begin)!;
                if (!SlimBindings.UseIl2CppMethodPointers) adapter = plain; // a JIT compiles every instantiation
                // IL2CPP: the player's own MoveNext / Current by method pointer; else the adapter if it was pre-compiled
                // (AotHint); else IEnumerator<T> (an adapter running fully shared is slower than the interface calls)
                else adapter = NativeEnums.Create(plain, ge.ReturnType, t)
                    ?? (Il2CppCode.HasOwnCode(se.GetMethod("Move")!) ? plain : (EnumAdapter)Activator.CreateInstance(typeof(IfaceEnum<>).MakeGenericType(t))!);
            }
            else adapter = Activator.CreateInstance(typeof(IfaceEnum<>).MakeGenericType(t))!;
            SlimBindings.LastEnumAdapter = adapter.GetType().Name;
            int reader = PoolIndex(adapter);
            int n = _hidden++;
            var e = Declare("$e" + n, typeof(object), fe.Pos);
            e.EnumAdapter = reader;
            Emit(Op.EnumBegin, e.Slot, coll.Slot, reader);
            EndStatement();
            int loopStart = _code.Count;
            // what the slot holds while the loop runs: the boxed struct enumerator, else the IEnumerator<T>
            var guard = ge != null && ge.ReturnType.IsValueType && !(adapter.GetType().IsGenericType && adapter.GetType().GetGenericTypeDefinition() == typeof(IfaceEnum<>)) ? ge.ReturnType : typeof(IEnumerator<>).MakeGenericType(t);
            Type vt = fe.DeclType ?? (fe.DeclTypeName != null ? ResolveTypeOrThrow(fe.DeclTypeName, fe.Pos) : st);
            bool same = ReferenceEquals(vt, st) || vt == t;
            bool castRef = !same && IsRef(t) && IsRef(vt) && !vt.IsAssignableFrom(t);
            if (!same && !castRef && !ExplicitlyConvertible(t, vt)) throw new SlimCsException($"{Name(t)} を {Name(vt)} の変数に入れられません (暗黙の変換がありません)", fe.Pos);

            var top = new Label();
            var cont = new Label();
            var brk = new Label();
            EmitJump(Op.EnumMove, brk, e.Slot, reader); // rotated loop
            Mark(top);
            Step(fe.Pos);
            var feenv = BeginInstance(fe.Body); // one scope instance per iteration, the loop variable in it (CompilerClosures)
            int inner = PushScope();
            var v = Declare(fe.Name, vt, fe.Pos);
            v.Enum ??= EnumTag(fe.DeclTypeName); // (var: the element type, a ScriptEnumType, gave it in Declare)
            if (same) Emit(Op.EnumCur, v.Slot, e.Slot, reader);
            else
            {
                int tmp = Temp(t);
                Emit(Op.EnumCur, tmp, e.Slot, reader);
                if (castRef) Emit(Op.CastRef, v.Slot, tmp, PoolIndex(vt));
                else EmitConvert(v.Slot, tmp, t, vt);
            }
            EndStatement();
            _loops.Add((brk, cont, _fins.Count));
            _enums.Add((e, _lamDepth));
            Statement(fe.Body);
            _enums.RemoveAt(_enums.Count - 1);
            _loops.RemoveAt(_loops.Count - 1);
            PopScope(inner);
            EndInstance();
            Mark(cont);
            EmitJump(Op.EnumMoveJ, top, e.Slot, reader);
            EndStatement();
            Mark(brk);
            CloseAfterLoop(feenv);
            _enumLoops.Add(new EnumLoop { Owner = _owner, Start = loopStart, End = _code.Count, Slot = e.Slot, Adapter = reader, Guard = guard });
            DisposeEnumerator(e);
            EndStatement();
            PopScope(mark);
        }

        // enumerators of the foreach loops being compiled: disposed at the loop's end, at a break and at a return.
        // When an exception leaves the loop: LoopCleanup, from the loops recorded here (a try / finally would put every
        // such script on the slower VM loop).
        readonly List<(Local E, int Depth)> _enums = new List<(Local, int)>();
        readonly List<EnumLoop> _enumLoops = new List<EnumLoop>();
        readonly List<LamRange> _lamRanges = new List<LamRange>();

        /// <summary>An enumerator in a ref slot that is, or may be, IDisposable.</summary>
        static bool Disposable(Type et) => !et.IsValueType && (typeof(IDisposable).IsAssignableFrom(et) || !et.IsSealed);

        void DisposeEnumerator(Local e)
        {
            if (e.EnumAdapter >= 0) { Emit(Op.EnumEnd, e.Slot, e.EnumAdapter); return; } // (EnumEnd clears the slot)
            var et = e.Type;
            DisposeCall(e, et);
            // cleared: an exception later in the same code finds no enumerator there to dispose again (LoopCleanup)
            if (Disposable(et)) Emit(Op.ConstRef, e.Slot, PoolIndex(null));
        }

        void DisposeCall(Local e, Type et)
        {
            Expr name = new NameExpr { Pos = 0, Name = e.Name, Local = e, Type = et };
            if (typeof(IDisposable).IsAssignableFrom(et)) { EmitCall(typeof(IDisposable).GetMethod("Dispose")!, name, Array.Empty<Expr>(), -1); return; }
            // an IEnumerator whose class may be disposable: (e as IDisposable)?.Dispose()
            var hole = new HoleExpr { Pos = 0 };
            Into(new NullCondExpr
            {
                Pos = 0, Hole = hole,
                Target = new IsExpr { Pos = 0, Operand = name, As = true, T = typeof(IDisposable) },
                Access = new CallExpr { Pos = 0, Callee = new MemberExpr { Pos = 0, Target = hole, Name = "Dispose" } },
            }, -1);
        }

        static bool HasEnumeratorShape(Type t) =>
            FindInstanceMethod(t, "MoveNext") is MethodInfo mn && mn.ReturnType == TBool && FindInstanceProperty(t, "Current") != null;

        static MethodInfo? FindInstanceMethod(Type t, string name)
        {
            foreach (var it in SelfAndInterfaces(t))
                if (it.GetMethod(name, BindingFlags.Public | BindingFlags.Instance, null, Type.EmptyTypes, null) is MethodInfo m) return m;
            return null;
        }

        static PropertyInfo? FindInstanceProperty(Type t, string name)
        {
            foreach (var it in SelfAndInterfaces(t))
                if (it.GetProperty(name, BindingFlags.Public | BindingFlags.Instance) is PropertyInfo p) return p;
            return null;
        }

        static IEnumerable<Type> SelfAndInterfaces(Type t)
        {
            yield return t;
            foreach (var i in t.GetInterfaces()) yield return i;
        }
    }
}
