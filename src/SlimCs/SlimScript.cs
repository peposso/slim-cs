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
            Func(source, typeof(TR), Array.Empty<string>()).Invoke<TR>;

        public static Func<T1, TR> Compile<T1, TR>(string arg1, string source) =>
            Func(source, typeof(TR), new[] { arg1 }, typeof(T1)).Invoke<T1, TR>;

        public static Func<T1, T2, TR> Compile<T1, T2, TR>(string arg1, string arg2, string source) =>
            Func(source, typeof(TR), new[] { arg1, arg2 }, typeof(T1), typeof(T2)).Invoke<T1, T2, TR>;

        public static Func<T1, T2, T3, TR> Compile<T1, T2, T3, TR>(string arg1, string arg2, string arg3, string source) =>
            Func(source, typeof(TR), new[] { arg1, arg2, arg3 }, typeof(T1), typeof(T2), typeof(T3)).Invoke<T1, T2, T3, TR>;

        public static Func<T1, T2, T3, T4, TR> Compile<T1, T2, T3, T4, TR>(string arg1, string arg2, string arg3, string arg4, string source) =>
            Func(source, typeof(TR), new[] { arg1, arg2, arg3, arg4 }, typeof(T1), typeof(T2), typeof(T3), typeof(T4)).Invoke<T1, T2, T3, T4, TR>;

        public static Action CompileAction(string source) =>
            Act(source, Array.Empty<string>()).Action;

        public static Action<T1> CompileAction<T1>(string arg1, string source) =>
            Act(source, new[] { arg1 }, typeof(T1)).Action<T1>;

        public static Action<T1, T2> CompileAction<T1, T2>(string arg1, string arg2, string source) =>
            Act(source, new[] { arg1, arg2 }, typeof(T1), typeof(T2)).Action<T1, T2>;

        public static Action<T1, T2, T3> CompileAction<T1, T2, T3>(string arg1, string arg2, string arg3, string source) =>
            Act(source, new[] { arg1, arg2, arg3 }, typeof(T1), typeof(T2), typeof(T3)).Action<T1, T2, T3>;

        public static Action<T1, T2, T3, T4> CompileAction<T1, T2, T3, T4>(string arg1, string arg2, string arg3, string arg4, string source) =>
            Act(source, new[] { arg1, arg2, arg3, arg4 }, typeof(T1), typeof(T2), typeof(T3), typeof(T4)).Action<T1, T2, T3, T4>;
    }
}
