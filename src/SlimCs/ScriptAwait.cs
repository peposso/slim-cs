using System;
using System.ComponentModel;
using System.Threading.Tasks;

namespace SlimCs
{
    /// <summary>
    /// What `await t` of a Task compiles to (CompilerAsync): calls on the Task (a class: no struct awaiter called by reflection).
    /// Not for scripts to call.
    /// </summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static class ScriptAwait
    {
        /// <summary>awaiter.OnCompleted(go): the continuation, on the context the await was in (as TaskAwaiter's).</summary>
        public static void OnCompleted(Task t, Action go) => t.GetAwaiter().OnCompleted(go);

        /// <summary>awaiter.GetResult() of a Task: its exception as it was thrown (not an AggregateException).</summary>
        public static void Check(Task t) { if (!t.IsCompletedSuccessfully) t.GetAwaiter().GetResult(); }
    }
}
