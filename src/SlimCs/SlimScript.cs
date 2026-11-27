using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;

namespace SlimCs
{
    /// <summary>Entry points: run a script string, or compile it to a delegate.</summary>
    public sealed class SlimScript
    {
        // values the host passes in (SetGlobal). Scripts read them and cannot assign them
        internal readonly Dictionary<string, Global> Globals = new Dictionary<string, Global>();

        /// <summary>Namespaces searched for type names (earlier ones win). `using X;` in a script adds to its own list.</summary>
        public readonly List<string> Namespaces = new List<string> { "System", "System.Collections.Generic" };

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
            else if (g.Obj != null) Unsafe.As<byte, T>(ref SlimBindings.Payload(g.Obj)) = value; // reuse the box
            else g.Obj = value;
        }

        /// <summary>Compiles the code into a script that can run any number of times. Errors in the code throw SlimCsException here.</summary>
        public ScriptProgram Parse(string code) =>
            Compiler.Compile(this, code ?? throw new ArgumentNullException(nameof(code)), Array.Empty<string>(), Type.EmptyTypes, null, false);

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

        /// <summary>Runs top-level statements and returns the value of the final expression (or null).</summary>
        public static object? Run(string source) => Compiler.Compile(null, source, Array.Empty<string>(), Type.EmptyTypes, null, false).Run();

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
    internal sealed class Fn<TR> { readonly ScriptProgram _p; public Fn(ScriptProgram p) => _p = p; public TR Invoke() => _p.Invoke<TR>(); }
    internal sealed class Fn<T1, TR> { readonly ScriptProgram _p; public Fn(ScriptProgram p) => _p = p; public TR Invoke(T1 a1) => _p.Invoke<T1, TR>(a1); }
    internal sealed class Ac<T1> { readonly ScriptProgram _p; public Ac(ScriptProgram p) => _p = p; public void Invoke(T1 a1) => _p.Action<T1>(a1); }
    internal sealed class Fn<T1, T2, TR> { readonly ScriptProgram _p; public Fn(ScriptProgram p) => _p = p; public TR Invoke(T1 a1, T2 a2) => _p.Invoke<T1, T2, TR>(a1, a2); }
    internal sealed class Ac<T1, T2> { readonly ScriptProgram _p; public Ac(ScriptProgram p) => _p = p; public void Invoke(T1 a1, T2 a2) => _p.Action<T1, T2>(a1, a2); }
    internal sealed class Fn<T1, T2, T3, TR> { readonly ScriptProgram _p; public Fn(ScriptProgram p) => _p = p; public TR Invoke(T1 a1, T2 a2, T3 a3) => _p.Invoke<T1, T2, T3, TR>(a1, a2, a3); }
    internal sealed class Ac<T1, T2, T3> { readonly ScriptProgram _p; public Ac(ScriptProgram p) => _p = p; public void Invoke(T1 a1, T2 a2, T3 a3) => _p.Action<T1, T2, T3>(a1, a2, a3); }
    internal sealed class Fn<T1, T2, T3, T4, TR> { readonly ScriptProgram _p; public Fn(ScriptProgram p) => _p = p; public TR Invoke(T1 a1, T2 a2, T3 a3, T4 a4) => _p.Invoke<T1, T2, T3, T4, TR>(a1, a2, a3, a4); }
    internal sealed class Ac<T1, T2, T3, T4> { readonly ScriptProgram _p; public Ac(ScriptProgram p) => _p = p; public void Invoke(T1 a1, T2 a2, T3 a3, T4 a4) => _p.Action<T1, T2, T3, T4>(a1, a2, a3, a4); }
}
