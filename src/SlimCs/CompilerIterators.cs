using System;
using System.Collections;
using System.Collections.Generic;

namespace SlimCs
{
    /// <summary>
    /// Iterators: a function returning IEnumerator / IEnumerable (or their &lt;T&gt;) with `yield return` / `yield break` in its
    /// body (the parser makes them calls of $yield / $yieldbreak). Its code:
    ///   entry:  MkIter result info it   (the iterator, the region as the call left it: its parameters)
    ///           Jmp end                 (the call returns the iterator; the body does not run yet)
    ///   body:   ...                     (ScriptIter.MoveNext runs from here, then from where it stopped)
    ///           IterYield it value resume; RetF   (yield return: the value out, the VM loop of MoveNext ends)
    ///   resume: ...
    ///           IterEnd it; RetF        (the end, or yield break)
    /// Not yet: yield inside try (C# runs the finally blocks on Dispose), script structs as the element type.
    /// </summary>
    internal sealed partial class Compiler
    {
        int _itSlot = -1; // the iterator's slot while an iterator body is compiled (-1: not in one)
        Type? _iterElem;

        static bool IsYield(Expr e, out bool brk)
        {
            brk = false;
            if (e is CallExpr { Callee: NameExpr n } && (n.Name == "$yield" || (brk = n.Name == "$yieldbreak"))) return true;
            return false;
        }

        /// <summary>The function's body has `yield` (lambdas cannot, as in C#).</summary>
        static bool IsIterator(LambdaExpr lam)
        {
            if (lam.Block == null) return false;
            bool found = false;
            Walk(lam.Block, x => { if (x is ExprStmt es && IsYield(es.E, out _)) found = true; });
            return found;
        }

        /// <summary>The element type of an iterator returning t, and whether it is enumerable (IEnumerable: may run again).</summary>
        static (Type Elem, bool Enumerable)? IterShape(Type t)
        {
            if (t == typeof(IEnumerator)) return (typeof(object), false);
            if (t == typeof(IEnumerable)) return (typeof(object), true);
            if (t.IsGenericType)
            {
                var d = t.GetGenericTypeDefinition();
                if (d == typeof(IEnumerator<>)) return (t.GetGenericArguments()[0], false);
                if (d == typeof(IEnumerable<>)) return (t.GetGenericArguments()[0], true);
            }
            return null;
        }

        /// <summary>CompileLambda: the body of an iterator function (see the class summary).</summary>
        void IteratorBody(LambdaExpr lam, LambdaInfo info, Type ret)
        {
            var shape = IterShape(ScriptTypes.Erase(ret)) ?? throw new SlimCsException("yield を使う関数は IEnumerator / IEnumerable (<T>) を返します", lam.Pos);
            var elem = shape.Elem;
            if (IsScriptStruct(elem)) throw new SlimCsException("スクリプトの struct を yield する反復子は未対応です", lam.Pos);
            var it = Declare("$it" + _hidden++, typeof(object), lam.Pos);
            EndStatement();
            Emit(Op.MkIter, _resRef, PoolIndex(info), it.Slot);
            EmitJump(Op.Jmp, _end);
            Barrier();
            info.IterEntry = _code.Count;
            info.IterType = typeof(ScriptIter<>).MakeGenericType(ScriptTypes.Erase(elem));
            info.IterRef = IsRef(elem);
            info.IterEnumerable = shape.Enumerable;
            var saved = (_itSlot, _iterElem);
            _itSlot = it.Slot; _iterElem = elem;
            try { Statement(lam.Block!); }
            finally { (_itSlot, _iterElem) = saved; }
            Emit(Op.IterEnd, it.Slot);
            Emit(Op.RetF);
            Barrier();
        }

        /// <summary>`yield return e;` / `yield break;` (an expression statement of $yield / $yieldbreak).</summary>
        void Yield(CallExpr call, bool brk)
        {
            if (_itSlot < 0) throw new SlimCsException("yield は IEnumerator / IEnumerable を返す関数の中だけで使えます", call.Pos);
            if (_tryDepth > 0) throw new SlimCsException("try の中の yield は未対応です", call.Pos);
            if (brk) { Emit(Op.IterEnd, _itSlot); Emit(Op.RetF); Barrier(); return; }
            var elem = _iterElem!;
            int slot = Temp(elem);
            IntoAs(call.Args[0], slot, elem);
            EndStatement();
            Emit(Op.IterYield, _itSlot, slot, 0);
            int patch = _code.Count - 1;
            Emit(Op.RetF);
            _code[patch] = _code.Count; // go on after the RetF
            Barrier();
        }
    }
}
