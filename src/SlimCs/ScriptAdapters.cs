#if !SLIMCS // shared with the runtime: a script compiler uses the host's
using System;
using System.Collections;
using System.Collections.Generic;

namespace SlimCs
{
    /// <summary>
    /// A script object passed where a host interface its class lists is expected (`class R : IReadOnlyList&lt;int&gt;` given
    /// to a host method, `Array.Sort(a, this)` of an IComparer): a host object that calls the class's methods.
    /// Compiler.EmitConvert wraps; the element / item types are the erased ones (a script class: ScriptObject).
    /// </summary>
    public static class ScriptAdapters
    {
        static readonly Dictionary<Type, Func<ScriptObject, object>> Makers = new Dictionary<Type, Func<ScriptObject, object>>();

        /// <summary>o as an iface (erased): an adapter made for that interface (null stays null).</summary>
        public static object? Wrap(object? o, Type iface)
        {
            if (o == null) return null;
            if (iface.IsInstanceOfType(o)) return o;
            var so = (ScriptObject)o;
            Func<ScriptObject, object>? make;
            lock (Makers)
                if (!Makers.TryGetValue(iface, out make))
                    Makers[iface] = make = Maker(iface);
            return make(so);
        }

        static Func<ScriptObject, object> Maker(Type iface)
        {
            if (iface == typeof(IDisposable)) return o => new Disposable(o);
            if (iface.IsGenericType)
            {
                var def = iface.GetGenericTypeDefinition();
                var a = iface.GetGenericArguments()[0];
                Type? impl = def == typeof(IComparer<>) ? typeof(Comparer<>)
                    : def == typeof(IEqualityComparer<>) ? typeof(EqualityComparer<>)
                    : def == typeof(IReadOnlyList<>) || def == typeof(IReadOnlyCollection<>) || def == typeof(IEnumerable<>) ? typeof(ReadOnlyList<>)
                    : null;
                if (impl != null)
                {
                    var t = impl.MakeGenericType(a);
                    return o => Activator.CreateInstance(t, o)!;
                }
            }
            throw new SlimCsException($"スクリプトのクラスは {iface.Name} としてホストに渡せません (IComparer<T> / IEqualityComparer<T> / IReadOnlyList<T> / IEnumerable<T> / IDisposable のどれかにします)", -1);
        }

        static Delegate Method(ScriptObject o, string name) => ScriptType.VirtualOf(o, name);

        sealed class Disposable : IDisposable
        {
            readonly ScriptObject _o; readonly Action<ScriptObject> _dispose;
            public Disposable(ScriptObject o) { _o = o; _dispose = (Action<ScriptObject>)Method(o, "Dispose"); }
            public void Dispose() => _dispose(_o);
        }

        sealed class Comparer<T> : IComparer<T>
        {
            readonly ScriptObject _o; readonly Func<ScriptObject, T, T, int> _compare;
            public Comparer(ScriptObject o) { _o = o; _compare = (Func<ScriptObject, T, T, int>)Method(o, "Compare"); }
            public int Compare(T x, T y) => _compare(_o, x, y);
        }

        /// <summary>`class C : IEqualityComparer&lt;T&gt;` given to a Dictionary / HashSet: its Equals(x, y) and GetHashCode(x).</summary>
        sealed class EqualityComparer<T> : IEqualityComparer<T>
        {
            readonly ScriptObject _o; readonly Func<ScriptObject, T, T, bool> _equals; readonly Func<ScriptObject, T, int> _hash;
            public EqualityComparer(ScriptObject o) { _o = o; _equals = (Func<ScriptObject, T, T, bool>)Method(o, "Equals"); _hash = (Func<ScriptObject, T, int>)Method(o, "GetHashCode"); }
            public bool Equals(T x, T y) => _equals(_o, x, y);
            public int GetHashCode(T x) => _hash(_o, x);
        }

        /// <summary>A list by its indexer and Count (enumerated by index: the script's own GetEnumerator is not used).</summary>
        sealed class ReadOnlyList<T> : IReadOnlyList<T>
        {
            readonly ScriptObject _o; readonly Func<ScriptObject, int, T> _item; readonly Func<ScriptObject, int> _count;
            public ReadOnlyList(ScriptObject o) { _o = o; _item = (Func<ScriptObject, int, T>)Method(o, "get_Item"); _count = (Func<ScriptObject, int>)Method(o, "get_Count"); }
            public T this[int index] => _item(_o, index);
            public int Count => _count(_o);
            public IEnumerator<T> GetEnumerator() { for (int i = 0, n = Count; i < n; i++) yield return this[i]; }
            IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
        }
    }
}
#endif
