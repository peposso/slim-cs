#if !SLIMCS // the runtime: not read by SlimCs itself (a script compiler uses the host's)
using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;

namespace SlimCs
{
    /// <summary>
    /// Entry points: run a script string, or compile it to a delegate.
    /// An instance is not thread safe: parse with it (Parse, Begin, Evaluate) and SetGlobal from one thread at a time.
    /// The static Run / Compile share nothing and can be called from any thread.
    /// </summary>
    public sealed class SlimScript
    {
        /// <summary>Scripts may name the internal types of asm too (for every engine; e.g. SlimCs compiling its own sources).</summary>
        public static void ShowInternalTypes(System.Reflection.Assembly asm) { lock (Compiler.InternalAsms) Compiler.InternalAsms.Add(asm); Compiler.ClearTypeCache(); }

        // registrations every new engine gets (the generated relays add theirs at startup: SlimCs.Generator)
        static Action<SlimScript>[] _auto = Array.Empty<Action<SlimScript>>();
        static readonly object AutoLock = new object();

        /// <summary>Runs register on every engine made from now on (the generated code calls it at startup).</summary>
        public static void AutoRegister(Action<SlimScript> register)
        {
            lock (AutoLock)
            {
                if (Array.IndexOf(_auto, register) >= 0) return;
                var a = new Action<SlimScript>[_auto.Length + 1];
                _auto.CopyTo(a, 0); a[_auto.Length] = register;
                _auto = a;
            }
        }

        public SlimScript() { Relays[typeof(Exception)] = (ScriptExceptionRelay.Id, typeof(ScriptExceptionRelay)); foreach (var r in _auto) r(this); }

        // values the host passes in (SetGlobal). Scripts read them and cannot assign them
        internal readonly Dictionary<string, Global> Globals = new Dictionary<string, Global>();

        // the strings of the names in the scripts parsed so far: a name used by many scripts is one string
        internal readonly NameTable Names = new NameTable();

        /// <summary>Namespaces searched for type names (earlier ones win). `using X;` in a script adds to its own list.</summary>
        public readonly List<string> Namespaces = new List<string>(DefaultNamespaces);

        /// <summary>The namespaces a script sees without a `using`: .NET's implicit usings (console apps) and System.Text.</summary>
        public static readonly string[] DefaultNamespaces =
            { "System", "System.Collections.Generic", "System.IO", "System.Linq", "System.Net.Http", "System.Threading", "System.Threading.Tasks", "System.Text" };

        /// <summary>
        /// How many loop iterations one run of a script may make (stops endless loops). 0: no limit (the default; loops then carry no counting instruction).
        /// A script uses the value set when it is parsed.
        /// </summary>
        public int MaxSteps;

        /// <summary>
        /// How deep the lambdas and functions of a script may recurse (a script uses the value set when it is parsed).
        /// Calls that need a VM loop of their own (through the host, or in a script with try) stop at 64 at most.
        /// </summary>
        public int MaxDepth = 1000;

        /// <summary>How deep statements and expressions may nest in the code (a deeper nesting would overflow the stack while parsing).</summary>
        public int MaxNesting = 64;

        /// <summary>
        /// How deep the tree of an expression may be (`1 + 1 + ... + 1`, `a.B().C()...`, statements and lambdas inside it count
        /// too): compiling a deeper one would overflow the stack, which ends the process.
        /// </summary>
        public int MaxExpressionDepth = DefaultMaxExpressionDepth;
        internal const int DefaultMaxExpressionDepth = 128;

        /// <summary>
        /// Registers a value scripts can read by name (an object, a number, a delegate). The same name replaces the value.
        /// T is the declared type, and it cannot change for a name (scripts compiled before rely on it).
        /// A script sees the names registered when it is parsed, and reads their values when a run starts.
        /// </summary>
        public unsafe void SetGlobal<T>(string name, T value)
        {
            if (!Globals.TryGetValue(name, out var g)) Globals[name] = g = new Global { Type = typeof(T) };
            else if (!ReferenceEquals(g.Type, typeof(T)))
                throw new InvalidOperationException($"'{name}' は {g.Type.Name} として登録してあります。{typeof(T).Name} には変えられません (SetGlobal<{g.Type.Name}> で渡すか、別の名前にします)");
            if (SlotOf<T>.IsRef) g.Obj = value; // references, structs holding them, Nullable<T>
            else if (Unsafe.SizeOf<T>() <= 8) { long bits = 0; Unsafe.As<long, T>(ref bits) = value; g.Bits = bits; }
            else if (g.Obj != null) Unsafe.As<byte, T>(ref Boxes.Payload(g.Obj)) = value; // reuse the box
            else g.Obj = value;
        }

        // host type -> relay factory id (ScriptRelays) and the relay's type
        internal readonly Dictionary<Type, (int Id, Type Relay)> Relays = new Dictionary<Type, (int, Type)>();

        // open generic host type (IEqualityComparer<>) -> its open generic relay (EqualityComparerRelay<>)
        internal readonly Dictionary<Type, Type> OpenRelays = new Dictionary<Type, Type>();

        // built in (CollectionRelays.cs), for every engine and SlimScript.Compile: class X : List<T> / HashSet<T> / Dictionary<K, V>
        static readonly Dictionary<Type, Type> BuiltinOpen = new Dictionary<Type, Type>
        {
            [typeof(System.Collections.Generic.List<>)] = typeof(ListRelay<>),
            [typeof(System.Collections.Generic.HashSet<>)] = typeof(HashSetRelay<>),
            [typeof(System.Collections.Generic.Dictionary<,>)] = typeof(DictionaryRelay<,>),
        };
        static readonly Dictionary<Type, (int Id, Type Relay)> BuiltinClosed = new Dictionary<Type, (int, Type)>();

        /// <summary>A built-in relay of t (List&lt;X&gt; and the like), or null.</summary>
        internal static (int Id, Type Relay)? BuiltinRelayOf(Type t)
        {
            var real = t is ScriptGenericType sg ? sg.UnderlyingSystemType : t;
            if (!real.IsGenericType || !BuiltinOpen.TryGetValue(real.GetGenericTypeDefinition(), out var open)) return null;
            lock (BuiltinClosed)
            {
                if (BuiltinClosed.TryGetValue(real, out var r)) return r;
                Type closed;
                try { closed = open.MakeGenericType(real.GetGenericArguments()); }
                catch (ArgumentException) { return null; }
                BuiltinClosed[real] = r = (ScriptRelays.Add(closed, (o, a) => MakeRelay(closed, o, a)), closed);
                return r;
            }
        }

        /// <summary>
        /// Registers the relay TRelay for script classes that list TBase as their base (a host class, abstract or not, or a
        /// host interface): make(scriptObject, baseConstructorArguments) returns it (<see cref="IScriptRelay"/>). The script sees
        /// TRelay's members as the base's (and `base.M(..)` as its `BaseM(..)`). A script sees the relays registered when it is parsed.
        /// </summary>
        public void AddRelay<TBase, TRelay>(Func<ScriptObject, object?[], TRelay> make) where TBase : class where TRelay : class, TBase, IScriptRelay
        {
            if (make == null) throw new ArgumentNullException(nameof(make));
            Relays[typeof(TBase)] = (ScriptRelays.Add((make, typeof(TBase)), (o, a) => make(o, a)), typeof(TRelay));
        }

        /// <summary>A relay whose base takes no constructor arguments.</summary>
        public void AddRelay<TBase, TRelay>(Func<ScriptObject, TRelay> make) where TBase : class where TRelay : class, TBase, IScriptRelay
        {
            if (make == null) throw new ArgumentNullException(nameof(make));
            Relays[typeof(TBase)] = (ScriptRelays.Add((make, typeof(TBase)), (o, a) => make(o)), typeof(TRelay));
        }

        /// <summary>
        /// Registers the open generic relay for script classes that list a construction of openBase as their base
        /// (`class ByName : IEqualityComparer&lt;Person&gt;`):
        /// <c>engine.AddRelay(typeof(IEqualityComparer&lt;&gt;), typeof(EqualityComparerRelay&lt;&gt;))</c>.
        /// The relay is closed the first time a script uses a construction of the base (the same relay written for that
        /// construction: no code is made at run time, <see cref="RelayOf"/> says which type).
        /// </summary>
        public void AddRelay(Type openBase, Type openRelay)
        {
            if (openBase == null) throw new ArgumentNullException(nameof(openBase));
            if (openRelay == null) throw new ArgumentNullException(nameof(openRelay));
            if (!openBase.IsGenericTypeDefinition) throw new ArgumentException($"{openBase} はオープンジェネリック型ではありません (typeof(IEqualityComparer<>) の形で渡します)", nameof(openBase));
            if (!openRelay.IsGenericTypeDefinition) throw new ArgumentException($"{openRelay} はオープンジェネリック型ではありません", nameof(openRelay));
            if (openRelay.GetGenericArguments().Length != openBase.GetGenericArguments().Length)
                throw new ArgumentException($"{openRelay} の型引数は {openBase} と同数でなければなりません", nameof(openRelay));
            if (!typeof(IScriptRelay).IsAssignableFrom(openRelay))
                throw new ArgumentException($"{openRelay} は IScriptRelay を実装していません", nameof(openRelay));
            if (!Derives(openRelay, openBase))
                throw new ArgumentException($"{openRelay} は {openBase} を継承 / 実装していません", nameof(openRelay));
            OpenRelays[openBase] = openRelay;
        }

        static bool Derives(Type openRelay, Type openBase)
        {
            for (var t = openRelay; t != null; t = t.BaseType)
            {
                if (t == openBase) return true;
                if (t.IsGenericType && t.GetGenericTypeDefinition() == openBase) return true;
                foreach (var i in t.GetInterfaces()) if (i.IsGenericType && i.GetGenericTypeDefinition() == openBase) return true;
            }
            return false;
        }

        /// <summary>
        /// The relay of host type t (a closed type): the registered one, or the registered open generic relay closed over
        /// t's arguments (and kept for the next script), or null.
        /// </summary>
        internal (int Id, Type Relay)? RelayOf(Type t)
        {
            if (Relays.TryGetValue(t, out var r)) return r;
            var real = t is ScriptGenericType sg ? sg.UnderlyingSystemType : t;
            if (Relays.TryGetValue(real, out r)) return r; // (IPair<P> of a script class: closed over its runtime IPair<ScriptObject>, one per engine)
            if (!real.IsGenericType || !OpenRelays.TryGetValue(real.GetGenericTypeDefinition(), out var open)) return BuiltinRelayOf(real);
            Type closed;
            try { closed = open.MakeGenericType(real.GetGenericArguments()); }
            catch (ArgumentException) { return null; } // (a constraint the base allows and the relay does not)
            Relays[real] = r = (ScriptRelays.Add(closed, (o, a) => MakeRelay(closed, o, a)), closed);
            return r;
        }

        static readonly Dictionary<Type, System.Reflection.ConstructorInfo[]> RelayCtors = new Dictionary<Type, System.Reflection.ConstructorInfo[]>();

        /// <summary>
        /// A closed generic relay for a script object: its constructor taking the script object first and the base's
        /// arguments (the same choice the generated factory makes: a value type by its exact type, a reference type by
        /// null or an instance).
        /// </summary>
        static object MakeRelay(Type relay, ScriptObject o, object?[] args)
        {
            System.Reflection.ConstructorInfo[] ctors;
            lock (RelayCtors)
            {
                if (!RelayCtors.TryGetValue(relay, out var c0)) RelayCtors[relay] = c0 = relay.GetConstructors();
                ctors = c0;
            }
            foreach (var c in ctors)
            {
                var ps = c.GetParameters();
                if (ps.Length != args.Length + 1 || !ps[0].ParameterType.IsInstanceOfType(o)) continue;
                bool ok = true;
                for (int i = 0; ok && i < args.Length; i++)
                {
                    var pt = ps[i + 1].ParameterType;
                    var v = args[i];
                    var nu = Nullable.GetUnderlyingType(pt);
                    ok = nu != null ? v == null || nu.IsInstanceOfType(v) // (a boxed T for T?)
                        : pt.IsValueType ? v != null && v.GetType() == pt
                        : v == null || pt.IsInstanceOfType(v);
                }
                if (!ok) continue;
                var all = new object?[args.Length + 1];
                all[0] = o;
                Array.Copy(args, 0, all, 1, args.Length);
                try { return c.Invoke(all); }
                catch (System.Reflection.TargetInvocationException e) when (e.InnerException != null) { System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(e.InnerException).Throw(); throw; }
            }
            throw new ArgumentException($"{relay.Name} に引数 {args.Length} 個で合うコンストラクタがありません");
        }

        /// <summary>Compiles the code into a script that can run any number of times. Errors in the code throw SlimCsException here.</summary>
        public ScriptProgram Parse(string code) =>
            Compiler.Compile(this, code ?? throw new ArgumentNullException(nameof(code)), Array.Empty<string>(), Type.EmptyTypes, null, false);

        /// <summary>
        /// Starts a script made of several sources: Add each (it is lexed at once, the buffer can be reused), then Build.
        /// </summary>
        public ScriptBuilder Begin() => new ScriptBuilder(this);

        /// <summary>Compiles several sources (name, code) into one script, in this order (ScriptBuilder).</summary>
        public ScriptProgram Parse(params (string Name, string Code)[] sources)
        {
            var b = Begin();
            foreach (var (name, code) in sources ?? throw new ArgumentNullException(nameof(sources))) b.Add(name, (code ?? throw new ArgumentNullException(nameof(sources))).AsSpan());
            return b.Build();
        }

        /// <summary>Compiles and runs the code (the result is dropped).</summary>
        public void Evaluate(string code) => Parse(code).Evaluate();

        /// <summary>Compiles and runs the code, and returns the value of `return` or of the last expression statement as TReturn.</summary>
        public TReturn? Evaluate<TReturn>(string code)
        {
            // a script that ends with a lambda: the delegate type asked for gives the lambda its type
            if (typeof(Delegate).IsAssignableFrom(typeof(TReturn)) && typeof(TReturn) != typeof(Delegate) && typeof(TReturn) != typeof(MulticastDelegate))
                return Compiler.Compile(this, code ?? throw new ArgumentNullException(nameof(code)), Array.Empty<string>(), Type.EmptyTypes, typeof(TReturn), false).Evaluate<TReturn>();
            return Parse(code).Evaluate<TReturn>();
        }

        /// <summary>
        /// Runs top-level statements and returns the value of the final expression (or null). An endless loop stops
        /// (SlimCsException): loops may run <see cref="RunMaxSteps"/> iterations (an engine of its own sets other limits: new SlimScript { MaxSteps = .. }).
        /// </summary>
        public static object? Run(string source)
        {
            var e = new SlimScript { MaxSteps = RunMaxSteps };
            var p = e.Parse(source);
            p.Raw = true; // (as the other static entry points: an exception of the host leaves as it is)
            return p.Run();
        }

        /// <summary>The loop limit of the static <see cref="Run(string)"/> (the static Compile ones have none: they run in loops of the host).</summary>
        public const int RunMaxSteps = 10_000_000;

        internal static ScriptProgram CompileProgram(string source, string arg, Type argType, Type result) =>
            Compiler.Compile(null, source, new[] { arg }, new[] { argType }, result, false);

        static ScriptProgram Func(string source, Type result, string[] names, params Type[] types) =>
            Compiler.Compile(null, source, names, types, result, false);

        static ScriptProgram Act(string source, string[] names, params Type[] types) =>
            Compiler.Compile(null, source, names, types, null, true);

        public static Func<TR> Compile<TR>(string source) =>
            new Fn<TR>(Func(source, typeof(TR), Array.Empty<string>())).Invoke;

        public static Func<T1, TR> Compile<T1, TR>(string arg1, string source) =>
            new Fn<T1, TR>(Func(source, typeof(TR), new[] { arg1 }, typeof(T1))).Invoke;

        public static Func<T1, T2, TR> Compile<T1, T2, TR>(string arg1, string arg2, string source) =>
            new Fn<T1, T2, TR>(Func(source, typeof(TR), new[] { arg1, arg2 }, typeof(T1), typeof(T2))).Invoke;

        public static Func<T1, T2, T3, TR> Compile<T1, T2, T3, TR>(string arg1, string arg2, string arg3, string source) =>
            new Fn<T1, T2, T3, TR>(Func(source, typeof(TR), new[] { arg1, arg2, arg3 }, typeof(T1), typeof(T2), typeof(T3))).Invoke;

        public static Func<T1, T2, T3, T4, TR> Compile<T1, T2, T3, T4, TR>(string arg1, string arg2, string arg3, string arg4, string source) =>
            new Fn<T1, T2, T3, T4, TR>(Func(source, typeof(TR), new[] { arg1, arg2, arg3, arg4 }, typeof(T1), typeof(T2), typeof(T3), typeof(T4))).Invoke;

        public static Action CompileAction(string source) =>
            Act(source, Array.Empty<string>()).Action;  // non-generic already

        public static Action<T1> CompileAction<T1>(string arg1, string source) =>
            new Ac<T1>(Act(source, new[] { arg1 }, typeof(T1))).Invoke;

        public static Action<T1, T2> CompileAction<T1, T2>(string arg1, string arg2, string source) =>
            new Ac<T1, T2>(Act(source, new[] { arg1, arg2 }, typeof(T1), typeof(T2))).Invoke;

        public static Action<T1, T2, T3> CompileAction<T1, T2, T3>(string arg1, string arg2, string arg3, string source) =>
            new Ac<T1, T2, T3>(Act(source, new[] { arg1, arg2, arg3 }, typeof(T1), typeof(T2), typeof(T3))).Invoke;

        public static Action<T1, T2, T3, T4> CompileAction<T1, T2, T3, T4>(string arg1, string arg2, string arg3, string arg4, string source) =>
            new Ac<T1, T2, T3, T4>(Act(source, new[] { arg1, arg2, arg3, arg4 }, typeof(T1), typeof(T2), typeof(T3), typeof(T4))).Invoke;
    
    }

    /// <summary>
    /// Whether values of T live in a reference slot: references, structs that hold references and Nullable&lt;T&gt; (as boxes).
    /// Decided once per T (a constant for the JIT; a static read for IL2CPP).
    /// </summary>
    internal static class SlotOf<T>
    {
        public static readonly bool IsNullable = Nullable.GetUnderlyingType(typeof(T)) != null;
        public static bool IsRef => RuntimeHelpers.IsReferenceOrContainsReferences<T>() || IsNullable;
    }

    /// <summary>
    /// For hot paths: `nul` is the caller's precomputed "this position is Nullable" bit. Nothing here depends on T at run
    /// time, and the class has no static fields: a static method of SlotOf&lt;T&gt; (which has one) makes IL2CPP check the
    /// class init on every call; a generic static field read even on a branch never taken adds il2cpp_rgctx_method_init;
    /// `default(T) == null` boxes on Debug / Mono.
    /// </summary>
    internal static class Slot
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static bool IsRef<T>(bool nul) => RuntimeHelpers.IsReferenceOrContainsReferences<T>() || nul;
    }

    /// <summary>A value registered with SetGlobal: small unmanaged values as bits, everything else as an object (structs boxed).</summary>
    internal sealed class Global
    {
        public Type Type = null!;
        public object? Obj;
        public long Bits;
    }

    // Delegates bound to non-generic instance methods of generic classes: CoreCLR calls delegates to
    // generic methods through an instantiating stub (slow); IL2CPP also skips the per-call rgctx init.
    // Delegate targets of SlimScript.Compile / CompileAction. Each Invoke is the whole call: rent the frame, write the arguments,
    // run the VM, read the result. No generic-method helpers (each costs IL2CPP an rgctx init check and MSVC may not
    // inline them) and no extra call levels: host -> Invoke -> Vm.Exec. Parameter slots are copied into fields.
    [Unity.IL2CPP.CompilerServices.Il2CppSetOption(Unity.IL2CPP.CompilerServices.Option.NullChecks, false)]
    [Unity.IL2CPP.CompilerServices.Il2CppSetOption(Unity.IL2CPP.CompilerServices.Option.ArrayBoundsChecks, false)]
    internal sealed unsafe class Fn<TR>
    {
        readonly ScriptProgram _p;
        public Fn(ScriptProgram p) { _p = p; }
        public TR Invoke()
        {
            var p = _p;
            var f = p.Rent();
            if (p.Prep) p.Prepare(f);
            try { if (p.Eh == null) Vm.Exec(p._codePtr, f.S, f.Refs, p._pool); else Vm.ExecEh(p._codePtr, f.S, f.Refs, p._pool, 0, p.Eh); }
            catch (Exception e) { var x = p.Failed(f, e); if (x == null) throw; throw x; }
            TR r = RuntimeHelpers.IsReferenceOrContainsReferences<TR>() || p.Nul < 0 ? (TR)f.Refs[0]! : Unsafe.Read<TR>(f.S);
            p.Return(f);
            return r;
        }
    }
    [Unity.IL2CPP.CompilerServices.Il2CppSetOption(Unity.IL2CPP.CompilerServices.Option.NullChecks, false)]
    [Unity.IL2CPP.CompilerServices.Il2CppSetOption(Unity.IL2CPP.CompilerServices.Option.ArrayBoundsChecks, false)]
    internal sealed unsafe class Fn<T1, TR>
    {
        readonly ScriptProgram _p;
        readonly int _s1;
        public Fn(ScriptProgram p) { _p = p; _s1 = p._params[0]; }
        public TR Invoke(T1 a1)
        {
            var p = _p;
            var f = p.Rent();
            { int sl = _s1; if (RuntimeHelpers.IsReferenceOrContainsReferences<T1>() || (p.Nul >> 0 & 1) != 0) f.Refs[sl] = a1; else { if (Unsafe.SizeOf<T1>() < sizeof(int)) *(long*)(f.S + sl) = 0; Unsafe.Write(f.S + sl, a1); } }
            if (p.Prep) p.Prepare(f);
            try { if (p.Eh == null) Vm.Exec(p._codePtr, f.S, f.Refs, p._pool); else Vm.ExecEh(p._codePtr, f.S, f.Refs, p._pool, 0, p.Eh); }
            catch (Exception e) { var x = p.Failed(f, e); if (x == null) throw; throw x; }
            TR r = RuntimeHelpers.IsReferenceOrContainsReferences<TR>() || p.Nul < 0 ? (TR)f.Refs[0]! : Unsafe.Read<TR>(f.S);
            p.Return(f);
            return r;
        }
    }
    [Unity.IL2CPP.CompilerServices.Il2CppSetOption(Unity.IL2CPP.CompilerServices.Option.NullChecks, false)]
    [Unity.IL2CPP.CompilerServices.Il2CppSetOption(Unity.IL2CPP.CompilerServices.Option.ArrayBoundsChecks, false)]
    internal sealed unsafe class Fn<T1, T2, TR>
    {
        readonly ScriptProgram _p;
        readonly int _s1;
        readonly int _s2;
        public Fn(ScriptProgram p) { _p = p; _s1 = p._params[0]; _s2 = p._params[1]; }
        public TR Invoke(T1 a1, T2 a2)
        {
            var p = _p;
            var f = p.Rent();
            { int sl = _s1; if (RuntimeHelpers.IsReferenceOrContainsReferences<T1>() || (p.Nul >> 0 & 1) != 0) f.Refs[sl] = a1; else { if (Unsafe.SizeOf<T1>() < sizeof(int)) *(long*)(f.S + sl) = 0; Unsafe.Write(f.S + sl, a1); } }
            { int sl = _s2; if (RuntimeHelpers.IsReferenceOrContainsReferences<T2>() || (p.Nul >> 1 & 1) != 0) f.Refs[sl] = a2; else { if (Unsafe.SizeOf<T2>() < sizeof(int)) *(long*)(f.S + sl) = 0; Unsafe.Write(f.S + sl, a2); } }
            if (p.Prep) p.Prepare(f);
            try { if (p.Eh == null) Vm.Exec(p._codePtr, f.S, f.Refs, p._pool); else Vm.ExecEh(p._codePtr, f.S, f.Refs, p._pool, 0, p.Eh); }
            catch (Exception e) { var x = p.Failed(f, e); if (x == null) throw; throw x; }
            TR r = RuntimeHelpers.IsReferenceOrContainsReferences<TR>() || p.Nul < 0 ? (TR)f.Refs[0]! : Unsafe.Read<TR>(f.S);
            p.Return(f);
            return r;
        }
    }
    [Unity.IL2CPP.CompilerServices.Il2CppSetOption(Unity.IL2CPP.CompilerServices.Option.NullChecks, false)]
    [Unity.IL2CPP.CompilerServices.Il2CppSetOption(Unity.IL2CPP.CompilerServices.Option.ArrayBoundsChecks, false)]
    internal sealed unsafe class Fn<T1, T2, T3, TR>
    {
        readonly ScriptProgram _p;
        readonly int _s1;
        readonly int _s2;
        readonly int _s3;
        public Fn(ScriptProgram p) { _p = p; _s1 = p._params[0]; _s2 = p._params[1]; _s3 = p._params[2]; }
        public TR Invoke(T1 a1, T2 a2, T3 a3)
        {
            var p = _p;
            var f = p.Rent();
            { int sl = _s1; if (RuntimeHelpers.IsReferenceOrContainsReferences<T1>() || (p.Nul >> 0 & 1) != 0) f.Refs[sl] = a1; else { if (Unsafe.SizeOf<T1>() < sizeof(int)) *(long*)(f.S + sl) = 0; Unsafe.Write(f.S + sl, a1); } }
            { int sl = _s2; if (RuntimeHelpers.IsReferenceOrContainsReferences<T2>() || (p.Nul >> 1 & 1) != 0) f.Refs[sl] = a2; else { if (Unsafe.SizeOf<T2>() < sizeof(int)) *(long*)(f.S + sl) = 0; Unsafe.Write(f.S + sl, a2); } }
            { int sl = _s3; if (RuntimeHelpers.IsReferenceOrContainsReferences<T3>() || (p.Nul >> 2 & 1) != 0) f.Refs[sl] = a3; else { if (Unsafe.SizeOf<T3>() < sizeof(int)) *(long*)(f.S + sl) = 0; Unsafe.Write(f.S + sl, a3); } }
            if (p.Prep) p.Prepare(f);
            try { if (p.Eh == null) Vm.Exec(p._codePtr, f.S, f.Refs, p._pool); else Vm.ExecEh(p._codePtr, f.S, f.Refs, p._pool, 0, p.Eh); }
            catch (Exception e) { var x = p.Failed(f, e); if (x == null) throw; throw x; }
            TR r = RuntimeHelpers.IsReferenceOrContainsReferences<TR>() || p.Nul < 0 ? (TR)f.Refs[0]! : Unsafe.Read<TR>(f.S);
            p.Return(f);
            return r;
        }
    }
    [Unity.IL2CPP.CompilerServices.Il2CppSetOption(Unity.IL2CPP.CompilerServices.Option.NullChecks, false)]
    [Unity.IL2CPP.CompilerServices.Il2CppSetOption(Unity.IL2CPP.CompilerServices.Option.ArrayBoundsChecks, false)]
    internal sealed unsafe class Fn<T1, T2, T3, T4, TR>
    {
        readonly ScriptProgram _p;
        readonly int _s1;
        readonly int _s2;
        readonly int _s3;
        readonly int _s4;
        public Fn(ScriptProgram p) { _p = p; _s1 = p._params[0]; _s2 = p._params[1]; _s3 = p._params[2]; _s4 = p._params[3]; }
        public TR Invoke(T1 a1, T2 a2, T3 a3, T4 a4)
        {
            var p = _p;
            var f = p.Rent();
            { int sl = _s1; if (RuntimeHelpers.IsReferenceOrContainsReferences<T1>() || (p.Nul >> 0 & 1) != 0) f.Refs[sl] = a1; else { if (Unsafe.SizeOf<T1>() < sizeof(int)) *(long*)(f.S + sl) = 0; Unsafe.Write(f.S + sl, a1); } }
            { int sl = _s2; if (RuntimeHelpers.IsReferenceOrContainsReferences<T2>() || (p.Nul >> 1 & 1) != 0) f.Refs[sl] = a2; else { if (Unsafe.SizeOf<T2>() < sizeof(int)) *(long*)(f.S + sl) = 0; Unsafe.Write(f.S + sl, a2); } }
            { int sl = _s3; if (RuntimeHelpers.IsReferenceOrContainsReferences<T3>() || (p.Nul >> 2 & 1) != 0) f.Refs[sl] = a3; else { if (Unsafe.SizeOf<T3>() < sizeof(int)) *(long*)(f.S + sl) = 0; Unsafe.Write(f.S + sl, a3); } }
            { int sl = _s4; if (RuntimeHelpers.IsReferenceOrContainsReferences<T4>() || (p.Nul >> 3 & 1) != 0) f.Refs[sl] = a4; else { if (Unsafe.SizeOf<T4>() < sizeof(int)) *(long*)(f.S + sl) = 0; Unsafe.Write(f.S + sl, a4); } }
            if (p.Prep) p.Prepare(f);
            try { if (p.Eh == null) Vm.Exec(p._codePtr, f.S, f.Refs, p._pool); else Vm.ExecEh(p._codePtr, f.S, f.Refs, p._pool, 0, p.Eh); }
            catch (Exception e) { var x = p.Failed(f, e); if (x == null) throw; throw x; }
            TR r = RuntimeHelpers.IsReferenceOrContainsReferences<TR>() || p.Nul < 0 ? (TR)f.Refs[0]! : Unsafe.Read<TR>(f.S);
            p.Return(f);
            return r;
        }
    }
    [Unity.IL2CPP.CompilerServices.Il2CppSetOption(Unity.IL2CPP.CompilerServices.Option.NullChecks, false)]
    [Unity.IL2CPP.CompilerServices.Il2CppSetOption(Unity.IL2CPP.CompilerServices.Option.ArrayBoundsChecks, false)]
    internal sealed unsafe class Ac<T1>
    {
        readonly ScriptProgram _p;
        readonly int _s1;
        public Ac(ScriptProgram p) { _p = p; _s1 = p._params[0]; }
        public void Invoke(T1 a1)
        {
            var p = _p;
            var f = p.Rent();
            { int sl = _s1; if (RuntimeHelpers.IsReferenceOrContainsReferences<T1>() || (p.Nul >> 0 & 1) != 0) f.Refs[sl] = a1; else { if (Unsafe.SizeOf<T1>() < sizeof(int)) *(long*)(f.S + sl) = 0; Unsafe.Write(f.S + sl, a1); } }
            if (p.Prep) p.Prepare(f);
            try { if (p.Eh == null) Vm.Exec(p._codePtr, f.S, f.Refs, p._pool); else Vm.ExecEh(p._codePtr, f.S, f.Refs, p._pool, 0, p.Eh); }
            catch (Exception e) { var x = p.Failed(f, e); if (x == null) throw; throw x; }
            p.Return(f);
        }
    }
    [Unity.IL2CPP.CompilerServices.Il2CppSetOption(Unity.IL2CPP.CompilerServices.Option.NullChecks, false)]
    [Unity.IL2CPP.CompilerServices.Il2CppSetOption(Unity.IL2CPP.CompilerServices.Option.ArrayBoundsChecks, false)]
    internal sealed unsafe class Ac<T1, T2>
    {
        readonly ScriptProgram _p;
        readonly int _s1;
        readonly int _s2;
        public Ac(ScriptProgram p) { _p = p; _s1 = p._params[0]; _s2 = p._params[1]; }
        public void Invoke(T1 a1, T2 a2)
        {
            var p = _p;
            var f = p.Rent();
            { int sl = _s1; if (RuntimeHelpers.IsReferenceOrContainsReferences<T1>() || (p.Nul >> 0 & 1) != 0) f.Refs[sl] = a1; else { if (Unsafe.SizeOf<T1>() < sizeof(int)) *(long*)(f.S + sl) = 0; Unsafe.Write(f.S + sl, a1); } }
            { int sl = _s2; if (RuntimeHelpers.IsReferenceOrContainsReferences<T2>() || (p.Nul >> 1 & 1) != 0) f.Refs[sl] = a2; else { if (Unsafe.SizeOf<T2>() < sizeof(int)) *(long*)(f.S + sl) = 0; Unsafe.Write(f.S + sl, a2); } }
            if (p.Prep) p.Prepare(f);
            try { if (p.Eh == null) Vm.Exec(p._codePtr, f.S, f.Refs, p._pool); else Vm.ExecEh(p._codePtr, f.S, f.Refs, p._pool, 0, p.Eh); }
            catch (Exception e) { var x = p.Failed(f, e); if (x == null) throw; throw x; }
            p.Return(f);
        }
    }
    [Unity.IL2CPP.CompilerServices.Il2CppSetOption(Unity.IL2CPP.CompilerServices.Option.NullChecks, false)]
    [Unity.IL2CPP.CompilerServices.Il2CppSetOption(Unity.IL2CPP.CompilerServices.Option.ArrayBoundsChecks, false)]
    internal sealed unsafe class Ac<T1, T2, T3>
    {
        readonly ScriptProgram _p;
        readonly int _s1;
        readonly int _s2;
        readonly int _s3;
        public Ac(ScriptProgram p) { _p = p; _s1 = p._params[0]; _s2 = p._params[1]; _s3 = p._params[2]; }
        public void Invoke(T1 a1, T2 a2, T3 a3)
        {
            var p = _p;
            var f = p.Rent();
            { int sl = _s1; if (RuntimeHelpers.IsReferenceOrContainsReferences<T1>() || (p.Nul >> 0 & 1) != 0) f.Refs[sl] = a1; else { if (Unsafe.SizeOf<T1>() < sizeof(int)) *(long*)(f.S + sl) = 0; Unsafe.Write(f.S + sl, a1); } }
            { int sl = _s2; if (RuntimeHelpers.IsReferenceOrContainsReferences<T2>() || (p.Nul >> 1 & 1) != 0) f.Refs[sl] = a2; else { if (Unsafe.SizeOf<T2>() < sizeof(int)) *(long*)(f.S + sl) = 0; Unsafe.Write(f.S + sl, a2); } }
            { int sl = _s3; if (RuntimeHelpers.IsReferenceOrContainsReferences<T3>() || (p.Nul >> 2 & 1) != 0) f.Refs[sl] = a3; else { if (Unsafe.SizeOf<T3>() < sizeof(int)) *(long*)(f.S + sl) = 0; Unsafe.Write(f.S + sl, a3); } }
            if (p.Prep) p.Prepare(f);
            try { if (p.Eh == null) Vm.Exec(p._codePtr, f.S, f.Refs, p._pool); else Vm.ExecEh(p._codePtr, f.S, f.Refs, p._pool, 0, p.Eh); }
            catch (Exception e) { var x = p.Failed(f, e); if (x == null) throw; throw x; }
            p.Return(f);
        }
    }
    [Unity.IL2CPP.CompilerServices.Il2CppSetOption(Unity.IL2CPP.CompilerServices.Option.NullChecks, false)]
    [Unity.IL2CPP.CompilerServices.Il2CppSetOption(Unity.IL2CPP.CompilerServices.Option.ArrayBoundsChecks, false)]
    internal sealed unsafe class Ac<T1, T2, T3, T4>
    {
        readonly ScriptProgram _p;
        readonly int _s1;
        readonly int _s2;
        readonly int _s3;
        readonly int _s4;
        public Ac(ScriptProgram p) { _p = p; _s1 = p._params[0]; _s2 = p._params[1]; _s3 = p._params[2]; _s4 = p._params[3]; }
        public void Invoke(T1 a1, T2 a2, T3 a3, T4 a4)
        {
            var p = _p;
            var f = p.Rent();
            { int sl = _s1; if (RuntimeHelpers.IsReferenceOrContainsReferences<T1>() || (p.Nul >> 0 & 1) != 0) f.Refs[sl] = a1; else { if (Unsafe.SizeOf<T1>() < sizeof(int)) *(long*)(f.S + sl) = 0; Unsafe.Write(f.S + sl, a1); } }
            { int sl = _s2; if (RuntimeHelpers.IsReferenceOrContainsReferences<T2>() || (p.Nul >> 1 & 1) != 0) f.Refs[sl] = a2; else { if (Unsafe.SizeOf<T2>() < sizeof(int)) *(long*)(f.S + sl) = 0; Unsafe.Write(f.S + sl, a2); } }
            { int sl = _s3; if (RuntimeHelpers.IsReferenceOrContainsReferences<T3>() || (p.Nul >> 2 & 1) != 0) f.Refs[sl] = a3; else { if (Unsafe.SizeOf<T3>() < sizeof(int)) *(long*)(f.S + sl) = 0; Unsafe.Write(f.S + sl, a3); } }
            { int sl = _s4; if (RuntimeHelpers.IsReferenceOrContainsReferences<T4>() || (p.Nul >> 3 & 1) != 0) f.Refs[sl] = a4; else { if (Unsafe.SizeOf<T4>() < sizeof(int)) *(long*)(f.S + sl) = 0; Unsafe.Write(f.S + sl, a4); } }
            if (p.Prep) p.Prepare(f);
            try { if (p.Eh == null) Vm.Exec(p._codePtr, f.S, f.Refs, p._pool); else Vm.ExecEh(p._codePtr, f.S, f.Refs, p._pool, 0, p.Eh); }
            catch (Exception e) { var x = p.Failed(f, e); if (x == null) throw; throw x; }
            p.Return(f);
        }
    }
}
#endif
