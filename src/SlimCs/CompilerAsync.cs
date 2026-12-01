using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace SlimCs
{
    /// <summary>
    /// async / await. An async function (Task, Task&lt;T&gt; or void) compiles as an iterator does (CompilerIterators):
    ///   entry:  MkAsync result info it cont   (the state, the region as the call left it; runs the body to its first stop)
    ///           Jmp end                       (the call returns the Task)
    ///   body:   ...
    ///           AsyncDone it value; RetF      (return, or the end: value -1)
    /// `await e` (a call of $await from the parser) is script code on hidden slots, so any awaitable works as in C#
    /// (GetAwaiter as an instance or extension method, a struct or class awaiter):
    ///           a = e.GetAwaiter()
    ///           if (!a.IsCompleted) { a.OnCompleted(cont); AsyncAwait it resume; RetF }   (cont: the state's Go)
    ///   resume: dst = a.GetResult()
    /// The temps of the expression around the await stay in the region (it is copied out and back with them).
    /// Not yet: async lambdas, ValueTask / UniTask / Awaitable as the return type (they are awaitable).
    /// </summary>
    internal sealed partial class Compiler
    {
        int _asyncIt = -1, _asyncCont = -1; // the async function being compiled: its state's slot, the continuation's
        Type? _asyncRet; // its result type (null: Task / void)
        bool _asyncInferring; Type? _asyncInferred;
        Type? _asyncBuilderType, _asyncSm; // a return type with an AsyncMethodBuilder: its builder, the state's type (AwaitSite) // an async lambda's type from its body (InferAsync): the type of its returns

        sealed class AwaitPlan
        {
            public HoleExpr Value = null!, Awaiter = null!, Cont = null!;
            public CallExpr GetAwaiter = null!, OnCompleted = null!, GetResult = null!;
            public MemberExpr IsCompleted = null!;
            public Type AwaiterType = null!;
            // a Task (no builder): IsCompleted / Result of the Task itself, ScriptAwait.OnCompleted / Check (no struct awaiter)
            public bool OfTask; public CallExpr? Check; public MemberExpr? Result;
        }
        readonly Dictionary<CallExpr, AwaitPlan> _awaits = new Dictionary<CallExpr, AwaitPlan>();

        static bool IsAwait(CallExpr c) => c.Callee is NameExpr { Name: "$await" };

        /// <summary>The result type of an async function returning t (TVoid: none), or null: not one async can return.</summary>
        static Type? AsyncResult(Type t, out bool isVoid)
        {
            isVoid = t == TVoid;
            if (isVoid || t == typeof(Task)) return TVoid;
            if (t.IsGenericType && t.GetGenericTypeDefinition() == typeof(Task<>)) return t.GetGenericArguments()[0];
            return null;
        }

        /// <summary>CompileLambda: the body of an async function (see the class summary).</summary>
        /// <summary>
        /// The AsyncMethodBuilder of t ([AsyncMethodBuilder(typeof(B))] on it: ValueTask, UniTask, Unity's Awaitable, ...) and the
        /// result type (SetResult's parameter; TVoid: none), or null.
        /// </summary>
        static (Type Builder, Type Result)? BuilderOf(Type t)
        {
            // by name, as the C# compiler does: libraries for older frameworks (UniTask) declare their own internal copy of the attribute
            // the constructor's argument, not the BuilderType property: IL2CPP's linker strips the getter nothing calls
            Type? bt = null;
            foreach (var d in t.GetCustomAttributesData())
                if (d.AttributeType.FullName == "System.Runtime.CompilerServices.AsyncMethodBuilderAttribute" && d.ConstructorArguments.Count == 1)
                    bt = d.ConstructorArguments[0].Value as Type;
            if (bt == null) return null;
            if (bt.IsGenericTypeDefinition) { if (!t.IsGenericType) return null; bt = bt.MakeGenericType(t.GetGenericArguments()); }
            var sr = bt.GetMethod("SetResult");
            if (sr == null) return null;
            var ps = sr.GetParameters();
            return (bt, ps.Length == 0 ? TVoid : ps[0].ParameterType);
        }

        static System.Reflection.MethodInfo BuilderMethod(Type bt, string name, Type[]? args = null)
        {
            var m = (args == null ? bt.GetMethod(name, Type.EmptyTypes) ?? bt.GetMethod(name) : bt.GetMethod(name, args)) ?? throw new SlimCsException($"{bt.Name} に {name} がありません", 0);
            return m;
        }

        void AsyncBody(LambdaExpr lam, LambdaInfo info, Type ret)
        {
            var eret = ScriptTypes.Erase(ret);
            // ValueTask / ValueTask<T>: the Task path, wrapped at the end (no builder: a value when it completed at once)
            bool valueTask = eret == typeof(ValueTask) || eret.IsGenericType && eret.GetGenericTypeDefinition() == typeof(ValueTask<>);
            var built = !valueTask && AsyncResult(eret, out bool isVoid) == null ? BuilderOf(eret) : null;
            isVoid = false;
            var res = valueTask ? (eret == typeof(ValueTask) ? TVoid : eret.GetGenericArguments()[0]) : built?.Result ?? AsyncResult(eret, out isVoid) ?? throw new SlimCsException($"async 関数は Task / Task<T> / void か、AsyncMethodBuilder を持つ型を返します ({Name(ret)})", lam.Pos);
            if (IsScriptStruct(res)) throw new SlimCsException("スクリプトの struct を返す async 関数は未対応です", lam.Pos);
            var it = Declare("$it" + _hidden++, typeof(object), lam.Pos);
            var cont = Declare("$cont" + _hidden++, typeof(Action), lam.Pos);
            EndStatement();
            Emit(Op.MkAsync, isVoid ? -1 : IsRef(eret) ? _resRef : _resVal, PoolIndex(info), it.Slot, cont.Slot);
            EmitJump(Op.Jmp, _end);
            Barrier();
            info.IterEntry = _code.Count;
            info.IterType = typeof(ScriptAsync<>).MakeGenericType(res == TVoid ? typeof(object) : ScriptTypes.Erase(res));
            info.IterRef = res == TVoid || IsRef(res);
            info.AsyncVoid = isVoid;
            info.AsyncNoResult = res == TVoid;
            info.AsyncValueTask = valueTask;
            if (built is { } b)
            {
                var sm = info.IterType;
                info.AsyncBuilder = new AsyncBuilder
                {
                    Create = b.Builder.GetMethod("Create", System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static) ?? throw new SlimCsException($"{b.Builder.Name} に Create がありません", lam.Pos),
                    Start = BuilderMethod(b.Builder, "Start").MakeGenericMethod(sm),
                    TaskGet = b.Builder.GetProperty("Task")?.GetGetMethod() ?? throw new SlimCsException($"{b.Builder.Name} に Task がありません", lam.Pos),
                    SetResult = b.Builder.GetMethod("SetResult")!,
                    SetException = BuilderMethod(b.Builder, "SetException", new[] { typeof(Exception) }),
                    RetRef = IsRef(eret), RetSize = IsRef(eret) ? 0 : SlotBytes(eret),
                };
            }
            var saved = (_asyncIt, _asyncCont, _asyncRet, _itSlot, _asyncBuilderType, _asyncSm);
            _asyncIt = it.Slot; _asyncCont = cont.Slot; _asyncRet = res == TVoid ? null : res; _itSlot = -1;
            _asyncBuilderType = built?.Builder; _asyncSm = info.IterType;
            try
            {
                if (lam.Block != null) Statement(lam.Block);
                else if (_asyncRet != null) AsyncReturn(lam.Body!, lam.Body!.Pos);
                else { Bind(lam.Body!); Into(lam.Body!, -1); EndStatement(); }
            }
            finally { (_asyncIt, _asyncCont, _asyncRet, _itSlot, _asyncBuilderType, _asyncSm) = saved; }
            Emit(Op.AsyncDone, it.Slot, -1);
            Emit(Op.RetF);
            Barrier();
        }

        /// <summary>
        /// The type of an async lambda with no delegate type to go by (Task.Run(async () => ...)): Task, or Task&lt;T&gt; when it
        /// returns T (as C#'s natural type). The code is thrown away (InferLambdaReturn).
        /// </summary>
        void InferAsync(LambdaExpr lam)
        {
            var it = Declare("$it" + _hidden++, typeof(object), lam.Pos);
            var cont = Declare("$cont" + _hidden++, typeof(Action), lam.Pos);
            var saved = (_asyncIt, _asyncCont, _asyncRet, _asyncInferring, _asyncInferred);
            _asyncIt = it.Slot; _asyncCont = cont.Slot; _asyncRet = null; _asyncInferring = true; _asyncInferred = null;
            try
            {
                if (lam.Body != null) { var bt = Bind(lam.Body); _asyncInferred = bt == TVoid ? null : bt; }
                else Statement(lam.Block!);
                var r = _asyncInferred == TNull ? typeof(object) : _asyncInferred;
                _inferred = r == null ? typeof(Task) : typeof(Task<>).MakeGenericType(ScriptTypes.Erase(r));
            }
            finally { (_asyncIt, _asyncCont, _asyncRet, _asyncInferring, _asyncInferred) = saved; }
        }

        /// <summary>`return e;` / `return;` in an async function: the Task's result, then out (after the finally blocks, as return).</summary>
        void AsyncReturn(Expr? value, int pos)
        {
            int slot = -1;
            if (_asyncInferring) { if (value != null) _asyncInferred ??= Bind(value); EndStatement(); return; }
            if (value != null)
            {
                if (_asyncRet == null) throw new SlimCsException("Task / void の async 関数の return に値は書けません", pos);
                slot = Temp(_asyncRet);
                IntoAs(value, slot, _asyncRet);
            }
            else if (_asyncRet != null) throw new SlimCsException("return に値が必要です", pos);
            for (int k = _enums.Count - 1; k >= 0; k--) if (_enums[k].Depth == _lamDepth) DisposeEnumerator(_enums[k].E);
            EndStatement();
            LeaveFinallies(0);
            Emit(Op.AsyncDone, _asyncIt, slot);
            Emit(Op.RetF);
            Barrier();
        }

        /// <summary>Bind of `await e`: the type of e.GetAwaiter().GetResult() (calls on holes: bound as any calls are).</summary>
        Type BindAwait(CallExpr aw)
        {
            if (_asyncIt < 0) throw new SlimCsException("await は async 関数の中だけで使えます", aw.Pos);
            var vt = Bind(aw.Args[0]);
            if (vt == TVoid || vt == TNull) throw new SlimCsException("await には値が必要です", aw.Pos);
            int pos = aw.Pos;
            var p = new AwaitPlan { Value = new HoleExpr { Pos = pos, Type = vt } };
            if (vt == typeof(Task) || vt.IsGenericType && vt.GetGenericTypeDefinition() == typeof(Task<>))
            {
                p.OfTask = true;
                if (_asyncBuilderType != null)
                {
                    // (a builder takes the awaiter when it stops: made only then)
                    p.GetAwaiter = new CallExpr { Pos = pos, Callee = new MemberExpr { Pos = pos, Target = p.Value, Name = "GetAwaiter" } };
                    p.AwaiterType = Bind(p.GetAwaiter);
                    p.Awaiter = new HoleExpr { Pos = pos, Type = p.AwaiterType };
                }
                p.IsCompleted = new MemberExpr { Pos = pos, Target = p.Value, Name = "IsCompleted" };
                Bind(p.IsCompleted);
                p.Cont = new HoleExpr { Pos = pos, Type = typeof(Action) };
                p.OnCompleted = new CallExpr { Pos = pos, Callee = new MemberExpr { Pos = pos, Target = new NameExpr { Pos = pos, Name = "SlimCs.ScriptAwait" }, Name = "OnCompleted" } };
                p.OnCompleted.Args.Add(p.Value); p.OnCompleted.Args.Add(p.Cont);
                Bind(p.OnCompleted);
                p.Check = new CallExpr { Pos = pos, Callee = new MemberExpr { Pos = pos, Target = new NameExpr { Pos = pos, Name = "SlimCs.ScriptAwait" }, Name = "Check" } };
                p.Check.Args.Add(p.Value);
                Bind(p.Check);
                Type tr = TVoid;
                if (vt != typeof(Task)) { p.Result = new MemberExpr { Pos = pos, Target = p.Value, Name = "Result" }; tr = Bind(p.Result); }
                _awaits[aw] = p;
                return aw.Type = tr;
            }
            p.GetAwaiter = new CallExpr { Pos = pos, Callee = new MemberExpr { Pos = pos, Target = p.Value, Name = "GetAwaiter" } };
            p.AwaiterType = Bind(p.GetAwaiter);
            p.Awaiter = new HoleExpr { Pos = pos, Type = p.AwaiterType };
            p.IsCompleted = new MemberExpr { Pos = pos, Target = p.Awaiter, Name = "IsCompleted" };
            if (Bind(p.IsCompleted) != TBool) throw new SlimCsException($"{Name(p.AwaiterType)} は IsCompleted を持ちません (await できません)", pos);
            p.Cont = new HoleExpr { Pos = pos, Type = typeof(Action) };
            p.OnCompleted = new CallExpr { Pos = pos, Callee = new MemberExpr { Pos = pos, Target = p.Awaiter, Name = "OnCompleted" } };
            p.OnCompleted.Args.Add(p.Cont);
            Bind(p.OnCompleted);
            p.GetResult = new CallExpr { Pos = pos, Callee = new MemberExpr { Pos = pos, Target = p.Awaiter, Name = "GetResult" } };
            var rt = Bind(p.GetResult);
            _awaits[aw] = p;
            return aw.Type = rt;
        }

        /// <summary>The builder's AwaitUnsafeOnCompleted (AwaitOnCompleted) for the await's awaiter.</summary>
        AwaitSite AwaitSiteOf(AwaitPlan p)
        {
            var at = ScriptTypes.Erase(p.AwaiterType);
            bool critical = typeof(System.Runtime.CompilerServices.ICriticalNotifyCompletion).IsAssignableFrom(at);
            var site = new AwaitSite { Type = at, IsRef = IsRef(p.AwaiterType), Size = IsRef(p.AwaiterType) ? 0 : SlotBytes(p.AwaiterType) };
            site.OnCompleted = BuilderMethod(_asyncBuilderType!, critical ? "AwaitUnsafeOnCompleted" : "AwaitOnCompleted").MakeGenericMethod(at, _asyncSm!);
            return site;
        }

        /// <summary>`await e` into dst (see the class summary).</summary>
        void IntoAwait(CallExpr aw, int dst)
        {
            if (_tryDepth > 0 && _catchEx.Count > 0) throw new SlimCsException("catch の中の await は未対応です", aw.Pos);
            var p = _awaits[aw];
            p.Value.Slot = Temp(p.Value.Type!);
            IntoAs(aw.Args[0], p.Value.Slot, p.Value.Type!);
            if (p.OfTask)
            {
                var ready = new Label();
                Jump(p.IsCompleted, true, ready);
                if (_asyncBuilderType != null)
                {
                    p.Awaiter.Slot = Temp(p.AwaiterType);
                    Into(p.GetAwaiter, p.Awaiter.Slot);
                    Emit(Op.AsyncAwaitB, _asyncIt, p.Awaiter.Slot, PoolIndex(AwaitSiteOf(p)), 0);
                }
                else
                {
                    p.Cont.Slot = _asyncCont;
                    Into(p.OnCompleted, -1);
                    Emit(Op.AsyncAwait, _asyncIt, 0);
                }
                int at = _code.Count - 1;
                Emit(Op.RetF);
                _code[at] = _code.Count;
                Barrier();
                Mark(ready);
                Into(p.Check!, -1);
                if (p.Result != null) Into(p.Result, dst);
                return;
            }
            p.Awaiter.Slot = Temp(p.AwaiterType);
            Into(p.GetAwaiter, p.Awaiter.Slot);
            var done = new Label();
            Jump(p.IsCompleted, true, done);
            if (_asyncBuilderType != null)
            {
                // the builder arranges the continuation (UniTask makes its promise there): after the step, from the copied region
                Emit(Op.AsyncAwaitB, _asyncIt, p.Awaiter.Slot, PoolIndex(AwaitSiteOf(p)), 0);
            }
            else
            {
                p.Cont.Slot = _asyncCont;
                Into(p.OnCompleted, -1);
                Emit(Op.AsyncAwait, _asyncIt, 0);
            }
            int patch = _code.Count - 1;
            Emit(Op.RetF);
            _code[patch] = _code.Count; // go on after the RetF
            Barrier();
            Mark(done);
            Into(p.GetResult, p.GetResult.Type == TVoid ? -1 : dst);
        }
    }
}
