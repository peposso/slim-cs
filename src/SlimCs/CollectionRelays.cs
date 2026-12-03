using System.Collections.Generic;

namespace SlimCs
{
    // Built-in relays (ScriptRelay.cs) of the collections script classes most often derive from (`class Names : HashSet<string>`):
    // SlimScript registers them, an engine's own AddRelay of the same type replaces them. Their methods are not virtual: the
    // script class's own `new` members are what script code calls, `base.Add(x)` calls the collection's (Compiler: a relay's M).
    // On IL2CPP an element type that is a value type needs its instantiation compiled in (a reference type shares one).

    public sealed class ListRelay<T> : List<T>, IScriptRelay
    {
        public ScriptObject Script { get; }
        public ListRelay(ScriptObject script) { Script = script; }
        public ListRelay(ScriptObject script, int capacity) : base(capacity) { Script = script; }
        public ListRelay(ScriptObject script, IEnumerable<T> items) : base(items) { Script = script; }
    }

    public sealed class HashSetRelay<T> : HashSet<T>, IScriptRelay
    {
        public ScriptObject Script { get; }
        public HashSetRelay(ScriptObject script) { Script = script; }
        public HashSetRelay(ScriptObject script, IEnumerable<T> items) : base(items) { Script = script; }
        public HashSetRelay(ScriptObject script, IEqualityComparer<T> comparer) : base(comparer) { Script = script; }
        public HashSetRelay(ScriptObject script, IEnumerable<T> items, IEqualityComparer<T> comparer) : base(items, comparer) { Script = script; }
    }

    public sealed class DictionaryRelay<TKey, TValue> : Dictionary<TKey, TValue>, IScriptRelay where TKey : notnull
    {
        public ScriptObject Script { get; }
        public DictionaryRelay(ScriptObject script) { Script = script; }
        public DictionaryRelay(ScriptObject script, int capacity) : base(capacity) { Script = script; }
        public DictionaryRelay(ScriptObject script, IEqualityComparer<TKey> comparer) : base(comparer) { Script = script; }
        public DictionaryRelay(ScriptObject script, IDictionary<TKey, TValue> items) : base(items) { Script = script; }
    }
}
