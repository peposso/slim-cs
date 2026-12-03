using System.Collections.Generic;

namespace SlimCs
{
    /// <summary>
    /// Key / Value of a KeyValuePair kept boxed (one holding references: `foreach (var kv in dict)`), read through a delegate
    /// invoker (CallD) instead of reflection (CallR, about 40x slower per call: docs/PERF_NOTES.md). Compiler.EmitCallTail.
    /// </summary>
    [System.ComponentModel.EditorBrowsable(System.ComponentModel.EditorBrowsableState.Never)]
    public static class BoxedPair
    {
        public static K Key<K, V>(object pair) => ((KeyValuePair<K, V>)pair).Key;
        public static V Value<K, V>(object pair) => ((KeyValuePair<K, V>)pair).Value;
    }
}
