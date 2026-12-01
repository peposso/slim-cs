using System.Collections.Generic;
using System.Runtime.CompilerServices;

namespace SlimCs
{
    /// <summary>
    /// C#'s captures for delegates that may outlive the code that made them. Captured variables stay frame slots (the code
    /// reads and writes them as before); each scope that runs more than once per run (a function / lambda body: per call; a
    /// loop body: per iteration) and whose variables an escaping lambda uses has an Env (Lua's upvalues):
    ///   - its captured variables get slots of their own (no later variable or temp reuses them: _pinVal / _pinRef);
    ///   - EnvClose at the start of each instance closes the Env of the one before (copies the values out of the slots);
    ///   - MkClosure binds the delegate to the running instances' Envs (a new delegate when one of them changed);
    ///   - a delegate whose Env is closed swaps the values into the slots around its run (Lam.RunSwapped).
    /// Top-level variables outside loops need none: a script with such lambdas gets a frame per run (FreshFrames).
    /// Lambdas that cannot escape (local functions only called) read the slots of the instance running, as before.
    /// </summary>
    internal sealed partial class Compiler
    {
        sealed class EnvScope { public HashSet<string> Names = null!; public HashSet<string> CallOnly = null!; public EnvLayout Layout = null!; public HashSet<string> Declared = new HashSet<string>(); }

        readonly List<EnvScope?> _envs = new List<EnvScope?>(); // the scope instances around the code being compiled (null: none)
        int _pinVal, _pinRef; // slots below these are fixed (captured variables): scopes ending do not give them back


        /// <summary>
        /// Names used by the lambdas in body that may outlive it (every lambda; a local function only when used as a value),
        /// with the names of the local functions they call (transitively).
        /// </summary>
        static HashSet<string> EscapingNames(object body) => Analyze(body).Escaping;

        sealed class BodyInfo
        {
            public HashSet<string> Escaping = new HashSet<string>();
            public HashSet<string> CallOnly = new HashSet<string>(); // `Func<..> g = x => ..;` locals only called: g(..)
        }
        static readonly ConditionalWeakTable<object, BodyInfo> BodyCache = new ConditionalWeakTable<object, BodyInfo>();

        static BodyInfo Analyze(object body)
        {
            if (BodyCache.TryGetValue(body, out var cached)) return cached;
            var r = new BodyInfo();
            var callees = new HashSet<NameExpr>();
            var funcs = new Dictionary<string, LambdaExpr>();
            var lambdas = new List<LambdaExpr>();
            var nameUses = new List<NameExpr>();
            var assigned = new HashSet<string>();
            var lamLocals = new Dictionary<string, LambdaExpr>();
            Walk(body, x =>
            {
                switch (x)
                {
                    case CallExpr { Callee: NameExpr cn }: callees.Add(cn); break;
                    case FuncDeclStmt fd: funcs[Bare(fd.Name)] = fd.Lambda; break;
                    case LambdaExpr le: lambdas.Add(le); break;
                    case NameExpr ne: nameUses.Add(ne); break;
                    case AssignExpr { Target: NameExpr an }: assigned.Add(an.Name); break;
                    case DeclStmt ds: foreach (var v in ds.Vars) if (v.Init is LambdaExpr vl) lamLocals[v.Name] = vl; break;
                }
            });
            if (lambdas.Count > 0)
            {
                var values = new HashSet<string>(); // names used other than as g(..)
                foreach (var n in nameUses) if (!callees.Contains(n)) values.Add(n.Name);
                var notEscaping = new HashSet<LambdaExpr>();
                foreach (var kv in funcs) if (!values.Contains(kv.Key)) notEscaping.Add(kv.Value);
                foreach (var kv in lamLocals)
                    if (!values.Contains(kv.Key) && !assigned.Contains(kv.Key) && !funcs.ContainsKey(kv.Key)) { notEscaping.Add(kv.Value); r.CallOnly.Add(kv.Key); funcs[kv.Key] = kv.Value; }
                // a call-only local called inside an escaping lambda runs when that one does (later, another instance): a closure
                for (bool more = r.CallOnly.Count > 0; more;)
                {
                    more = false;
                    var used = new HashSet<string>();
                    foreach (var le in lambdas) if (!notEscaping.Contains(le)) LambdaNames(le, used);
                    foreach (var name in new List<string>(r.CallOnly))
                        if (used.Contains(name)) { r.CallOnly.Remove(name); notEscaping.Remove(lamLocals[name]); funcs.Remove(name); more = true; }
                }
                foreach (var le in lambdas) if (!notEscaping.Contains(le)) LambdaNames(le, r.Escaping);
                Expand(r.Escaping, funcs);
            }
            BodyCache.AddOrUpdate(body, r);
            return r;
        }

        /// <summary>The names a lambda uses, not its own parameters (those are not the outer scope's).</summary>
        static void LambdaNames(LambdaExpr le, HashSet<string> into)
        {
            var mine = new HashSet<string>();
            Names(le, mine);
            foreach (var p in le.Params) mine.Remove(p.Name);
            into.UnionWith(mine);
        }

        static string Bare(string fn) => fn.IndexOf('`') is int k && k >= 0 ? fn.Substring(0, k) : fn;

        /// <summary>Adds the names of the local functions the names call (until nothing new).</summary>
        static void Expand(HashSet<string> names, Dictionary<string, LambdaExpr> funcs)
        {
            var done = new HashSet<string>();
            bool more = true;
            while (more)
            {
                more = false;
                foreach (var kv in funcs)
                    if (names.Contains(kv.Key) && done.Add(kv.Key)) { Names(kv.Value, names); more = true; break; }
            }
        }

        /// <summary>A scope instance starts (body: its code, for the names): its Env slot, EnvClose. Null: no captured variables.</summary>
        EnvScope? BeginInstance(object? body, bool fnBody = false)
        {
            EnvScope? sc = null;
            if (body != null && _inlineDepth == 0 && EscapingNames(body) is var names && names.Count > 0)
            {
                sc = new EnvScope { Names = names, CallOnly = Analyze(body).CallOnly, Layout = new EnvLayout() };
                sc.Layout.EnvSlot = _localRef++;
                if (_localRef > _maxRef) _maxRef = _localRef;
                _ref = System.Math.Max(_ref, _localRef); _outerMaxRef = System.Math.Max(_outerMaxRef, _localRef);
                Pin();
                // a recursive call's return puts the region back: its Envs first (LambdaInfo.Restore)
                if (_curFn != null)
                {
                    var es = _curFn.EnvSlots ?? System.Array.Empty<int>();
                    System.Array.Resize(ref es, es.Length + 1);
                    es[es.Length - 1] = sc.Layout.EnvSlot;
                    _curFn.EnvSlots = es;
                }
                // a function body closes its loops' Envs too (EnvSlots grows as they are compiled): a return from inside a loop
                // leaves its Env open, and the code before the loop may use those slots for temps
                if (fnBody && _curFn != null) Emit(Op.EnvCloseFn, PoolIndex(_curFn));
                else Emit(Op.EnvClose, sc.Layout.EnvSlot);
                _lastInc = _lastMov = -1;
            }
            if (sc != null && !fnBody) _begun.Add((sc, _curFn));
            _envs.Add(sc);
            return sc;
        }

        // the loop-body scopes begun so far, with the function they are in (TryBody: a catch closes those of its try)
        readonly List<(EnvScope Scope, LambdaInfo? Fn)> _begun = new List<(EnvScope, LambdaInfo?)>();

        /// <summary>
        /// A catch starts: the Envs of the loops in its try (from `from` in _begun) are closed. An exception that left such a
        /// loop left its Env open, and an enclosing loop's next pass may use the slots for temps (as after a loop: CloseAfterLoop).
        /// </summary>
        void CloseInCatch(int from)
        {
            var done = new HashSet<int>();
            for (int i = from; i < _begun.Count; i++)
                if (ReferenceEquals(_begun[i].Fn, _curFn) && done.Add(_begun[i].Scope.Layout.EnvSlot)) Emit(Op.EnvClose, _begun[i].Scope.Layout.EnvSlot);
            _lastInc = _lastMov = -1;
        }

        void EndInstance() => _envs.RemoveAt(_envs.Count - 1);

        /// <summary>
        /// After a loop (break too): its body's last Env is closed. Open, its slots would be the frame's still, and the code of an
        /// enclosing loop before the declarations (compiled before they were pinned) may use them for temps on its next pass.
        /// </summary>
        void CloseAfterLoop(EnvScope? sc)
        {
            if (sc == null) return;
            Emit(Op.EnvClose, sc.Layout.EnvSlot);
            _lastInc = _lastMov = -1;
        }

        void Pin() { _pinVal = System.Math.Max(_pinVal, _localVal); _pinRef = System.Math.Max(_pinRef, _localRef); }

        /// <summary>Declare: a captured variable of the scope instance being compiled gets a fixed slot in its Env.</summary>
        void EnvDeclared(Local l, bool isRef)
        {
            if (_envs.Count == 0 || _inlineDepth > 0 || !(_envs[_envs.Count - 1] is EnvScope sc) || !sc.Names.Contains(l.Name)) return;
            sc.Layout.Add(l.Slot, isRef ? 0 : l.Size, isRef);
            sc.Declared.Add(l.Name);
            Pin();
        }

        /// <summary>The Envs a lambda (or local function used as a value) made here is bound to: the scopes whose captured names it uses.</summary>
        EnvLayout[]? ClosureEnvs(LambdaExpr lam, bool declaredOnly = true, string? intoLocal = null)
        {
            if (_inlineDepth > 0) return null;
            // `Func<..> g = x => ..;` only called (g(..)): it runs while its scope instance does
            if (intoLocal != null && _envs.Count > 0 && _envs[_envs.Count - 1] is EnvScope top && top.CallOnly.Contains(intoLocal)) return null;
            HashSet<string>? names = null;
            List<EnvLayout>? r = null;
            foreach (var sc in _envs)
            {
                if (sc == null) continue;
                if (names == null)
                {
                    names = new HashSet<string>();
                    LambdaNames(lam, names);
                    foreach (var kv in _localFuncs) if (names.Contains(kv.Key)) { Expand(names, _localFuncs); break; }
                }
                // (a local function is made where its block starts, before the variables it uses may be declared)
                if ((declaredOnly ? sc.Declared : sc.Names).Overlaps(names)) (r ??= new List<EnvLayout>()).Add(sc.Layout);
            }
            return r?.ToArray();
        }

        bool _lamNoEscape; // EmitCall: the lambda argument being compiled goes to a method that keeps no delegate

        static readonly HashSet<string> ListCalls = new HashSet<string> { "ForEach", "Find", "FindAll", "FindIndex", "FindLast", "FindLastIndex", "Exists", "TrueForAll", "RemoveAll", "ConvertAll", "Sort", "BinarySearch" };
        // LINQ that runs the delegate before it returns (not Where / Select / OrderBy ...: their results keep it)
        static readonly HashSet<string> EagerLinq = new HashSet<string> { "Any", "All", "Count", "LongCount", "Sum", "Min", "Max", "Average", "First", "FirstOrDefault", "Last", "LastOrDefault", "Single", "SingleOrDefault", "Aggregate", "ToDictionary", "ToLookup", "MinBy", "MaxBy" };

        /// <summary>A host method that only calls a delegate argument while it runs (the delegate cannot outlive the scope instance).</summary>
        static bool KeepsNoDelegate(System.Reflection.MethodBase m)
        {
            var dt = m.DeclaringType;
            if (dt == null) return false;
            if (dt == typeof(System.Linq.Enumerable)) return EagerLinq.Contains(m.Name);
            if (dt == typeof(System.Array)) return ListCalls.Contains(m.Name);
            if (dt.IsGenericType && dt.GetGenericTypeDefinition() == typeof(List<>)) return ListCalls.Contains(m.Name);
            return false;
        }

        HashSet<string>? _valueFuncs; // HoistFunctions: the statement list's functions used as values
        readonly Dictionary<string, LambdaExpr> _localFuncs = new Dictionary<string, LambdaExpr>(); // declared functions by name (ClosureEnvs)

        /// <summary>Local functions of a statement list used as values (not only called): their delegates are closures.</summary>
        static HashSet<string> ValueFuncs(List<Stmt> stmts)
        {
            var funcs = new HashSet<string>();
            foreach (var s in stmts) if (s is FuncDeclStmt fd) funcs.Add(Bare(fd.Name));
            var r = new HashSet<string>();
            if (funcs.Count == 0) return r;
            var callees = new HashSet<NameExpr>();
            var uses = new List<NameExpr>();
            foreach (var s in stmts)
                Walk(s, x => { if (x is CallExpr { Callee: NameExpr cn }) callees.Add(cn); else if (x is NameExpr ne && funcs.Contains(ne.Name)) uses.Add(ne); });
            foreach (var n in uses) if (!callees.Contains(n)) r.Add(n.Name);
            return r;
        }
    }
}
