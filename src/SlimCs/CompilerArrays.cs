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
            var tt = Bind(ix.Target);
            if (tt.IsArray)
            {
                if (tt.GetArrayRank() != 1 || ix.Args.Count != 1) throw new SlimCsException("only one-dimensional arrays are supported", ix.Pos);
                var e = tt.GetElementType()!;
                if (!IsSupported(e)) throw new SlimCsException($"array element type '{e}' is not supported", ix.Pos);
                var it = Bind(ix.Args[0]);
                if (!ImplicitlyConvertible(it, TInt)) throw new SlimCsException($"cannot convert {Name(it)} to int", ix.Args[0].Pos);
                ix.Elem = e;
                return ix.Type = e;
            }
            if (IsMarker(tt) || tt == TNull || !(IsRef(tt) || IsStruct(tt))) throw new SlimCsException($"cannot index {Name(tt)}", ix.Pos);
            var props = tt.GetProperties(BindingFlags.Public | BindingFlags.Instance).Where(p => p.GetIndexParameters().Length == ix.Args.Count).ToList();
            var getter = PickOverload(props.Select(p => p.GetGetMethod()).Where(g => g != null).Select(g => g!), ix.Args)
                ?? throw new SlimCsException($"'{tt.Name}' has no indexer matching the arguments", ix.Pos);
            if (!IsSupported(getter.ReturnType)) throw new SlimCsException($"indexer type '{getter.ReturnType}' is not supported", ix.Pos);
            ix.Indexer = props.First(p => p.GetGetMethod() == getter);
            return ix.Type = getter.ReturnType;
        }

        Type BindNewArray(NewArrayExpr na)
        {
            var e = ResolveTypeOrThrow(na.ElemTypeName, na.Pos);
            if (na.Size != null && !ImplicitlyConvertible(Bind(na.Size), TInt)) throw new SlimCsException("array size must be an int", na.Size.Pos);
            if (na.Size is LitExpr { Value: int n } && na.Init != null && n != na.Init.Count)
                throw new SlimCsException("array size does not match the initializer", na.Pos);
            if (na.Init != null)
                foreach (var x in na.Init)
                {
                    var xt = Bind(x);
                    if (!ImplicitlyConvertible(xt, e)) throw new SlimCsException($"cannot convert {Name(xt)} to {Name(e)}", x.Pos);
                }
            na.Elem = e;
            return na.Type = e.MakeArrayType();
        }

        // ---------------- element ops ----------------

        static (int Ld, int St) ElemOps(Type e)
        {
            if (IsRef(e)) return (Op.LdElemRef, Op.StElemRef);
            if (IsStruct(e)) return (Op.LdElemS, Op.StElemS);
            if (e == TBool) return (Op.LdElemU8, Op.StElemU8);
            if (e == TChar) return (Op.LdElemU16, Op.StElemU16);
            return Is32(e) ? (Op.LdElem4, Op.StElem4) : (Op.LdElem8, Op.StElem8);
        }

        void EmitElem(int op, int a, int b, int c, Type e)
        {
            _code.Add(op); _code.Add(a); _code.Add(b); _code.Add(c);
            if (op == Op.LdElemS || op == Op.StElemS) _code.Add(SlimBindings.SizeOf(e));
            _lastInc = _lastMov = -1;
        }

        /// <summary>Array and index slots of ix (evaluated once; reused by compound assignment / ++).</summary>
        (int Arr, int Idx) ArrIdx(IndexExpr ix)
        {
            if (ix.CachedArr >= 0) return (ix.CachedArr, ix.CachedIdx);
            int arr = Any(ix.Target);
            int idx = AnyAs(ix.Args[0], TInt);
            return (arr, idx);
        }

        void IntoIndex(IndexExpr ix, int dst)
        {
            var t = ix.Type!;
            if (dst < 0) dst = Temp(t);
            if (ix.Elem != null)
            {
                var (arr, idx) = ArrIdx(ix);
                EmitElem(ElemOps(t).Ld, dst, arr, idx, t);
                return;
            }
            EmitCall(ix.Indexer!.GetGetMethod()!, ix.Target, ix.Args, dst);
        }

        void StoreIndex(IndexExpr ix, int arr, int idx, int src)
        {
            if (ix.Elem != null) { EmitElem(ElemOps(ix.Type!).St, arr, idx, src, ix.Type!); return; }
            var setter = ix.Indexer!.GetSetMethod() ?? throw new SlimCsException("indexer is read-only", ix.Pos);
            var ps = setter.GetParameters();
            var ops = new int[ps.Length];
            for (int i = 0; i < ix.Args.Count; i++) ops[i] = AnyAs(ix.Args[i], ps[i].ParameterType);
            ops[ps.Length - 1] = src;
            EmitCallRaw(setter, ix.Target, ops, -1);
        }

        void AssignIndex(AssignExpr a, IndexExpr ix, int dst)
        {
            var et = ix.Type!;
            int arr = -1, idx = -1;
            if (ix.Elem != null) { (arr, idx) = ArrIdx(ix); ix.CachedArr = arr; ix.CachedIdx = idx; }
            int src;
            if (a.Compound == null) src = AnyAs(a.Value, et);
            else
            {
                var bt = a.Compound.Type!;
                int tmp = Temp(bt);
                Binary(a.Compound, tmp);
                if (bt == et) src = tmp;
                else { src = Temp(et); EmitConvert(src, tmp, bt, et); }
            }
            StoreIndex(ix, arr, idx, src);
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
            Increment(tmp, t, u.Op == "++" ? 1 : -1);
            StoreIndex(ix, arr, idx, tmp);
            ix.CachedArr = ix.CachedIdx = -1;
            if (!u.Postfix && dst >= 0) EmitMove(dst, tmp, t);
        }

        void IntoNewArray(NewArrayExpr na, int dst)
        {
            if (dst < 0) dst = Temp(na.Type!);
            var e = na.Elem!;
            int size = na.Size != null ? AnyAs(na.Size, TInt) : ConstSlot(na.Init!.Count);
            Emit(Op.NewArr, dst, PoolIndex(e), size);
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
            if (ct == TNull || IsMarker(ct) || ct == TVoid) throw new SlimCsException($"cannot iterate over {Name(ct)}", fe.Coll.Pos);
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
            if (lt != TInt || !(ct.IsArray || HasIntIndexer(ct)))
            {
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
            if (!castRef && !ExplicitlyConvertible(et, vt)) throw new SlimCsException($"cannot convert {Name(et)} to {Name(vt)}", fe.Pos);

            var top = new Label();
            var cont = new Label();
            var brk = new Label();
            EmitJump(Op.JGeI32, brk, i.Slot, len.Slot);
            Mark(top);
            int inner = PushScope();
            var v = Declare(fe.Name, vt, fe.Pos);
            if (castRef) Emit(Op.CastRef, v.Slot, Any(elem), PoolIndex(vt));
            else IntoAs(elem, v.Slot, vt);
            EndStatement();
            _loops.Add((brk, cont, _fins.Count));
            Statement(fe.Body);
            _loops.RemoveAt(_loops.Count - 1);
            PopScope(inner);
            Mark(cont);
            Increment(i.Slot, TInt, 1);
            EmitJump(Op.JLtI32, top, i.Slot, len.Slot); // fused into IncJLtI32
            EndStatement();
            Mark(brk);
            PopScope(mark);
        }

        static bool HasIntIndexer(Type t)
        {
            foreach (var p in t.GetProperties(BindingFlags.Public | BindingFlags.Instance))
            {
                var ip = p.GetIndexParameters();
                if (ip.Length == 1 && ip[0].ParameterType == TInt && p.GetGetMethod() != null) return true;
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
            var ct = coll.Type;
            var getEnum = ct.GetMethod("GetEnumerator", BindingFlags.Public | BindingFlags.Instance, null, Type.EmptyTypes, null);
            Type? et = getEnum?.ReturnType;
            if (getEnum == null || !IsSupported(et!) || !HasEnumeratorShape(et!))
            {
                // interface implementations (explicit ones included)
                getEnum = null;
                foreach (var it in SelfAndInterfaces(ct))
                    if (it.IsGenericType && it.GetGenericTypeDefinition() == typeof(System.Collections.Generic.IEnumerable<>)) { getEnum = it.GetMethod("GetEnumerator"); break; }
                if (getEnum == null && typeof(System.Collections.IEnumerable).IsAssignableFrom(ct)) getEnum = typeof(System.Collections.IEnumerable).GetMethod("GetEnumerator");
                if (getEnum == null) throw new SlimCsException($"foreach needs an array, a Count/Length + int indexer, or GetEnumerator() ('{ct.Name}')", fe.Coll.Pos);
                et = getEnum.ReturnType;
            }
            int n = _hidden++;
            var e = Declare("$e" + n, et!, fe.Pos);
            EmitCall(getEnum, new NameExpr { Pos = fe.Pos, Name = coll.Name }, Array.Empty<Expr>(), e.Slot);
            EndStatement();

            Expr EnumName() => new NameExpr { Pos = fe.Pos, Name = e.Name };
            Expr MoveNext() => new CallExpr { Pos = fe.Pos, Callee = new MemberExpr { Pos = fe.Pos, Target = EnumName(), Name = "MoveNext" } };
            var current = new MemberExpr { Pos = fe.Pos, Target = EnumName(), Name = "Current" };
            var ct2 = Bind(current);
            if (Bind(MoveNext()) != TBool) throw new SlimCsException($"'{et!.Name}.MoveNext()' must return bool", fe.Coll.Pos);
            Type vt = fe.DeclType ?? (fe.DeclTypeName != null ? ResolveTypeOrThrow(fe.DeclTypeName, fe.Pos) : ct2);
            if (!ExplicitlyConvertible(ct2, vt) && !(IsRef(ct2) && IsRef(vt))) throw new SlimCsException($"cannot convert {Name(ct2)} to {Name(vt)}", fe.Pos);

            var top = new Label();
            var cont = new Label();
            var brk = new Label();
            Jump(MoveNext(), false, brk); // rotated loop
            EndStatement();
            Mark(top);
            int inner = PushScope();
            var v = Declare(fe.Name, vt, fe.Pos);
            if (IsRef(ct2) && IsRef(vt) && !vt.IsAssignableFrom(ct2)) Emit(Op.CastRef, v.Slot, Any(current), PoolIndex(vt)); // object Current -> typed variable (checked, like C#)
            else IntoAs(current, v.Slot, vt);
            EndStatement();
            _loops.Add((brk, cont, _fins.Count));
            Statement(fe.Body);
            _loops.RemoveAt(_loops.Count - 1);
            PopScope(inner);
            Mark(cont);
            Jump(MoveNext(), true, top);
            EndStatement();
            Mark(brk);
            if (typeof(IDisposable).IsAssignableFrom(et))
            {
                EmitCall(typeof(IDisposable).GetMethod("Dispose")!, EnumName(), Array.Empty<Expr>(), -1);
                EndStatement();
            }
            PopScope(mark);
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
