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
        static void TargetLambda(Expr e, Type target)
        {
            if (!(e is LambdaExpr lam) || lam.DelegateType != null) return;
            if (!LambdaFits(lam, target)) throw new SlimCsException($"the lambda does not match {target.Name}", lam.Pos);
            lam.DelegateType = target;
        }

        static bool LambdaFits(LambdaExpr lam, Type param)
        {
            if (!typeof(Delegate).IsAssignableFrom(param) || param == typeof(Delegate) || param == typeof(MulticastDelegate) || param.ContainsGenericParameters) return false;
            var inv = param.GetMethod("Invoke");
            if (inv == null) return false;
            var ps = inv.GetParameters();
            if (ps.Length != lam.Params.Count || ps.Length > 4) return false;
            if (inv.ReturnType != TVoid && !IsSupported(inv.ReturnType)) return false;
            for (int i = 0; i < ps.Length; i++)
            {
                var pt = ps[i].ParameterType;
                if (pt.IsByRef || !IsSupported(pt)) return false;
                if (lam.Params[i].Type != null && lam.Params[i].Type != pt) return false;
            }
            return true;
        }

        void IntoLambda(LambdaExpr lam, int dst)
        {
            var dt = lam.DelegateType!;
            var inv = dt.GetMethod("Invoke")!;
            var ps = inv.GetParameters();
            var ret = inv.ReturnType;
            for (int i = 0; i < ps.Length; i++)
                if (lam.Params[i].TypeName != null && ResolveTypeOrThrow(lam.Params[i].TypeName!, lam.Params[i].Pos) != ps[i].ParameterType)
                    throw new SlimCsException($"lambda parameter '{lam.Params[i].Name}' must be {Name(ps[i].ParameterType)}", lam.Params[i].Pos);
            if (dst < 0) dst = Temp(dt);

            var over = new Label();
            EmitJump(Op.Jmp, over);
            int entry = _code.Count;
            _barrier = entry; _lastInc = _lastMov = -1;

            // ---- enter: own frame region, own return target ----
            var saved = (_result, _void, _sawVoidReturn, _end, _loops, _resVal, _resRef, _localVal, _val, _localRef, _ref, _outerMaxVal, _outerMaxRef, _lamVal, _lamRef);
            var savedEh = (_fins, _catchEx, _owner);
            _fins = new List<(Label, int)>(); _catchEx = new List<int>(); _owner = entry;
            int index = _lamSizes.Count;
            _lamSizes.Add((0, 0));
            bool pass2 = _lamVal >= 0;
            int baseVal = pass2 ? _lamVal : _maxVal, baseRef = pass2 ? _lamRef : _maxRef;
            if (pass2)
            {
                var own = _lamSizesIn![index];
                _lamVal = baseVal + own.Val; _lamRef = baseRef + own.Ref; // nested lambdas go after this one's own slots
            }
            _lamDepth++;
            _localVal = _val = _outerMaxVal = baseVal;
            _localRef = _ref = _outerMaxRef = baseRef;

            int cache = _localRef++;
            if (ret != TVoid)
            {
                if (IsRef(ret)) _resRef = _localRef++;
                else { _resVal = _localVal; _localVal += SlotBytes(ret); }
            }
            int resSlot = ret == TVoid ? 0 : IsRef(ret) ? _resRef : _resVal;
            _val = _localVal; _ref = _localRef;
            _maxVal = Math.Max(_maxVal, _localVal); _maxRef = Math.Max(_maxRef, _localRef);
            _outerMaxVal = _localVal; _outerMaxRef = _localRef;

            _result = ret == TVoid ? null : ret;
            _void = ret == TVoid;
            _sawVoidReturn = false;
            _end = new Label();
            _loops = new List<(Label, Label, int)>();

            int mark = PushScope();
            var slots = new int[ps.Length];
            for (int i = 0; i < ps.Length; i++) slots[i] = Declare(lam.Params[i].Name, ps[i].ParameterType, lam.Params[i].Pos).Slot;
            if (lam.Body != null)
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
            else Statement(lam.Block!);
            PopScope(mark);
            Mark(_end);
            Emit(Op.Ret);

            // ---- leave ----
            _lamSizes[index] = (_outerMaxVal - baseVal, _outerMaxRef - baseRef);
            int nextVal = _lamVal, nextRef = _lamRef;
            (_result, _void, _sawVoidReturn, _end, _loops, _resVal, _resRef, _localVal, _val, _localRef, _ref, _outerMaxVal, _outerMaxRef, _lamVal, _lamRef) = saved;
            (_fins, _catchEx, _owner) = savedEh;
            _lamDepth--;
            if (pass2) { _lamVal = nextVal; _lamRef = nextRef; } // siblings after this lambda and its children

            Mark(over);
            var info = new LambdaInfo
            {
                DelegateType = dt,
                Entry = entry,
                ParamSlots = slots,
                ResultSlot = resSlot,
                ParamTypes = Array.ConvertAll(ps, p => p.ParameterType),
                ReturnType = ret,
            };
            Emit(Op.MkLambda, dst, PoolIndex(info), cache);
        }
    }
}
