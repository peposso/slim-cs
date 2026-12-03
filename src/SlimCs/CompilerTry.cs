using System;

namespace SlimCs
{
#if !SLIMCS // shared with the runtime: a script compiler uses the host's
    /// <summary>A protected range of code: exceptions raised there (by the code body `Owner`) go to Handler.</summary>
    internal sealed class EhEntry
    {
        public int Owner;          // entry offset of the code body (0 = script, else a lambda's entry)
        public int Start, End;     // [Start, End) instruction offsets
        public int Handler;        // where to continue
        public Type? CatchType;    // null = catch everything
        public int ExRef;          // refs slot that receives the exception
    }
#endif

    /// <summary>
    /// try / catch / finally. Only programs with a `try` run on Vm.ExecEh (a try/catch around the dispatch loop that
    /// looks the faulting instruction up in the table). A finally block is compiled once as a subroutine
    /// (CallFin / RetFin) and called on every exit: normal end, exception (then rethrow), break / continue / return.
    /// Layout:
    ///   tryStart: try-body; CallFin; Jmp end
    ///   catch_i:  catch-body; CallFin; Jmp end          (entries cover [tryStart, tryEnd))
    ///   any:      CallFin; Rethrow                      (finally only; covers [tryStart, catchEnd))
    ///   fin:      finally-body; RetFin
    ///   end:
    /// </summary>
    internal sealed partial class Compiler
    {
        void Try(TryStmt ts)
        {
            _tryDepth++;
            try { TryBody(ts); } finally { _tryDepth--; }
        }

        void TryBody(TryStmt ts)
        {
            int mark = PushScope();
            int n = _hidden++;
            Label? fin = ts.Finally != null ? new Label() : null;
            int ret = fin != null ? Declare("$fr" + n, TInt, ts.Pos).Slot : -1;
            int any = fin != null ? Declare("$fx" + n, typeof(object), ts.Pos).Slot : -1;
            EndStatement();
            var end = new Label();

            if (fin != null) _fins.Add((fin, ret));
            int tryStart = _code.Count;
            Barrier();
            int begun = _begun.Count;
            Statement(ts.Try);
            int tryEnd = _code.Count;
            CallFinally(fin, ret);
            EmitJump(Op.Jmp, end);

            foreach (var (typeName, var, body, pos) in ts.Catches)
            {
                var ct = typeName == null ? typeof(Exception) : ResolveTypeOrThrow(typeName, pos);
                if (!typeof(Exception).IsAssignableFrom(ct) && !(ct is ScriptClassType sct && sct.Class.RelayFor(typeof(Exception)) != null)) throw new SlimCsException($"'{ct.Name}' は例外の型ではありません", pos);
                int cm = PushScope();
                int exSlot = var != null ? Declare(var, ct, pos).Slot : Declare("$ex" + _hidden++, ct, pos).Slot;
                EndStatement();
                _eh.Add(new EhEntry { Owner = _owner, Start = tryStart, End = tryEnd, Handler = _code.Count, CatchType = typeName == null ? null : ct, ExRef = exSlot });
                Barrier();
                CloseInCatch(begun);
                _catchEx.Add(exSlot);
                Statement(body);
                _catchEx.RemoveAt(_catchEx.Count - 1);
                PopScope(cm);
                CallFinally(fin, ret);
                EmitJump(Op.Jmp, end);
            }
            int catchEnd = _code.Count;

            if (fin != null)
            {
                _fins.RemoveAt(_fins.Count - 1);
                // exceptions from the try or a catch: run the finally, then rethrow
                _eh.Add(new EhEntry { Owner = _owner, Start = tryStart, End = catchEnd, Handler = _code.Count, CatchType = null, ExRef = any });
                Barrier();
                CallFinally(fin, ret);
                Emit(Op.Rethrow, any);
                Mark(fin);
                var savedLoops = _loops;
                _loops = new System.Collections.Generic.List<(Label, Label, int)>(); // no break/continue out of a finally
                Statement(ts.Finally!);
                _loops = savedLoops;
                EndStatement();
                Emit(Op.RetFin, ret);
            }
            Mark(end);
            PopScope(mark);
        }

        void CallFinally(Label? fin, int ret)
        {
            if (fin == null) return;
            EmitJump(Op.CallFin, fin, ret);
        }

        /// <summary>Runs the finally blocks entered after `depth` (innermost first) before a jump out of them.</summary>
        void LeaveFinallies(int depth)
        {
            for (int i = _fins.Count - 1; i >= depth; i--) EmitJump(Op.CallFin, _fins[i].Fin, _fins[i].Ret);
        }

        void Barrier() { _barrier = _code.Count; _lastInc = _lastMov = -1; }
    }
}
