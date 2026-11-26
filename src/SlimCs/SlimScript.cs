using System;

namespace SlimCs
{
    /// <summary>Entry points: run a script string, or compile it to a delegate.</summary>
    public static class SlimScript
    {
        /// <summary>Compiles a script whose result type is inferred (for <see cref="ScriptProgram.Run"/>).</summary>
        public static ScriptProgram Parse(string source) =>
            Compiler.Compile(source, Array.Empty<string>(), Type.EmptyTypes, null, false);

        /// <summary>Runs top-level statements and returns the value of the final expression (or null).</summary>
        public static object? Run(string source) => Parse(source).Run();

        internal static ScriptProgram CompileProgram(string source, string arg, Type argType, Type result) =>
            Compiler.Compile(source, new[] { arg }, new[] { argType }, result, false);

        static ScriptProgram Func(string source, Type result, string[] names, params Type[] types) =>
            Compiler.Compile(source, names, types, result, false);

        static ScriptProgram Act(string source, string[] names, params Type[] types) =>
            Compiler.Compile(source, names, types, null, true);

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
