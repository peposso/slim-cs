using System;
using System.Collections.Generic;

namespace SlimCs
{
    /// <summary>
    /// One-pass compile (a script whose result type is known). The layout of the frame depends on what the whole script
    /// needs (the constants come first, then the top level's captured region, the top level, each lambda's captured region
    /// and own region), so the slots are numbered per region while compiling: value slots of region r start at
    /// VT + (r &lt;&lt; Span), references at RT + (r &lt;&lt; Span). At the end the regions are laid out one after the other
    /// and every slot number is moved there (Relocate): the operands of every instruction (Op.Imm / Op.ExtImm mark the
    /// operands that hold other numbers: those keep theirs; any other operand at or above VT is a slot) and the slots kept
    /// outside the code (lambdas, closure layouts, the exception table, parameters, names).
    /// Before: two passes, the first only to count the constants and region sizes (about a third of the compile time).
    /// </summary>
    internal sealed partial class Compiler
    {
        const int VT = 1 << 28, RT = 1 << 30, Span = 16, SpanMask = (1 << Span) - 1;
        const int RConst = 0, RTopCap = 1, RTop = 2, RExtra = 3, RLam0 = 4; // lambda i: its captured region RLam0 + 2i, its own RLam0 + 2i + 1
        const int MaxRegions = (RT - VT) >> Span;

        readonly bool _tags;
        int _extraRef = TagR(RExtra); // references after every region (ApplyFixups: call sites' spare boxes, return boxes)
        int[]? _vBase, _rBase;        // Relocate: where each region starts
        readonly List<(LambdaInfo Info, int Index)> _tagInfos = new List<(LambdaInfo, int)>();

        sealed class TagOverflow : Exception { }

        static int TagV(int r) => VT + (r << Span);
        static int TagR(int r) => RT + (r << Span);
        static int RCap(int lam) => RLam0 + 2 * lam;
        static int ROwn(int lam) => RLam0 + 2 * lam + 1;

        /// <summary>One pass: the captured region of region r (no size needed: it has a numbering of its own).</summary>
        void TagCap(int r)
        {
            if (r + 1 >= MaxRegions) throw new TagOverflow();
            _capVal = TagV(r); _capValEnd = _capVal + (1 << Span);
            _capRef = TagR(r); _capRefEnd = _capRef + (1 << Span);
        }

        /// <summary>Where slot v ended up (a slot of the fixed area, or any number below VT: itself).</summary>
        int Moved(int v)
        {
            if (v < VT || _vBase == null) return v;
            if (v < RT) { int d = v - VT; return _vBase[d >> Span] + (d & SpanMask); }
            int e = v - RT; return _rBase![e >> Span] + (e & SpanMask);
        }

        static int Up8(int n) => (n + 7) & ~7;

        /// <summary>Lays the regions out and moves every slot there. False: a region outgrew its numbering (compile again in two passes).</summary>
        bool Relocate()
        {
            int lams = _lamSizes.Count, regions = RLam0 + 2 * lams;
            if (regions > MaxRegions) return false;
            int topV = Math.Max(_outerMaxVal, _localVal) - TagV(RTop), topR = Math.Max(_outerMaxRef, _localRef) - TagR(RTop), extra = _extraRef - TagR(RExtra);
            if (topV > 1 << Span || topR > 1 << Span || extra > 1 << Span || 8 * _consts.Count > 1 << Span) return false;
            var vb = new int[regions]; var rb = new int[regions];
            int v = _resBytes, r = 1; // (the result: value bytes [0, _resBytes), reference 0)
            vb[RConst] = v; v += 8 * _consts.Count; rb[RConst] = r;
            vb[RTopCap] = v; v += Up8(Math.Min(_topCap.Val, 1 << Span)); rb[RTopCap] = r; r += Math.Min(_topCap.Ref, 1 << Span);
            vb[RTop] = v; v += Up8(topV); rb[RTop] = r; r += topR;
            for (int i = 0; i < lams; i++)
            {
                var cap = _capSizes[i]; var own = _lamSizes[i];
                if (own.Val > 1 << Span || own.Ref > 1 << Span) return false;
                vb[RCap(i)] = v; v += Up8(Math.Min(cap.Val, 1 << Span)); rb[RCap(i)] = r; r += Math.Min(cap.Ref, 1 << Span);
                vb[ROwn(i)] = v; v += Up8(own.Val); rb[ROwn(i)] = r; r += own.Ref;
            }
            vb[RExtra] = v; rb[RExtra] = r; r += extra;
            _vBase = vb; _rBase = rb;
            _maxVal = v; _maxRef = r;

            // the code: every operand but immediates (a jump target, size, count, pool index, ... is below VT: Moved keeps it)
            var code = _code;
            for (int i = 0, n = code.Count; i < n;)
            {
                int op = code[i];
                if (op == Op.Ext)
                {
                    int sub = code[i + 1], cnt = Op.ExtArity[sub], m = Op.ExtImm[sub];
                    for (int k = 1; k <= cnt; k++) if ((m >> k & 1) == 0) code[i + 1 + k] = Moved(code[i + 1 + k]);
                    i += cnt + 2;
                    continue;
                }
                int len = Op.Arity[op] + (op == Op.CallW ? code[i + 3] : op == Op.CallR || op == Op.CallD ? code[i + 2] : op == Op.CallL ? 2 * code[i + 5] : op == Op.CallF ? 2 * code[i + 4] + 2 : 0);
                int mask = Op.Imm[op];
                for (int k = 1; k <= len; k++) if (k > 7 || (mask >> k & 1) == 0) code[i + k] = Moved(code[i + k]);
                i += len + 1;
            }

            // the slots kept outside the code
            foreach (var (info, i) in _tagInfos)
            {
                info.ValBase = vb[RCap(i)]; info.ValSize = vb[ROwn(i)] + _lamSizes[i].Val - vb[RCap(i)];
                info.RefBase = rb[RCap(i)]; info.RefSize = rb[ROwn(i)] + _lamSizes[i].Ref - rb[RCap(i)];
                MapInfo(info);
            }
            foreach (var o in _pool)
                if (o is LambdaInfo li) MapInfo(li);
                else if (o is EnvLayout el) MapEnv(el);
            foreach (var e in _eh) e.ExRef = Moved(e.ExRef);
            for (int i = 0; i < _enumLoops.Count; i++) { var l = _enumLoops[i]; l.Slot = Moved(l.Slot); _enumLoops[i] = l; }
            for (int i = 0; i < _paramSlots.Length; i++) _paramSlots[i] = Moved(_paramSlots[i]);
            return true;
        }

        // (Moved keeps a moved slot where it is: a lambda / layout reached twice is moved once)
        void MapInfo(LambdaInfo info)
        {
            var p = info.ParamSlots;
            for (int k = 0; k < p.Length; k++) p[k] = Moved(p[k]);
            info.ResultSlot = Moved(info.ResultSlot);
            info.BusySlot = Moved(info.BusySlot);
            if (info.EnvSlots is int[] es) for (int k = 0; k < es.Length; k++) es[k] = Moved(es[k]);
            if (info.Envs != null) foreach (var el in info.Envs) MapEnv(el);
        }

        void MapEnv(EnvLayout el)
        {
            el.EnvSlot = Moved(el.EnvSlot);
            for (int k = 0; k < el.Vals.Count; k++) { var x = el.Vals[k]; el.Vals[k] = (Moved(x.Slot), x.Size); }
            for (int k = 0; k < el.Refs.Count; k++) el.Refs[k] = Moved(el.Refs[k]);
        }
    }
}
