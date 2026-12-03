#if !SLIMCS // shared with the runtime: a script compiler uses the host's
using System;
using System.Collections.Generic;

namespace SlimCs
{
    /// <summary>
    /// A relay: a host class written ahead (no code is generated at run time) that derives from a host base class
    /// (abstract or not) or implements a host interface, for script classes that list that type as their base
    /// (`class Goblin : EnemyBase`). Register it with <see cref="SlimScript.AddRelay{TBase, TRelay}(Func{ScriptObject, object[], TRelay})"/>;
    /// a generic base takes its open generic relay (<c>engine.AddRelay(typeof(IEqualityComparer&lt;&gt;), typeof(EqualityComparerRelay&lt;&gt;))</c>).
    /// <list type="bullet">
    /// <item>`new Goblin()` in a script makes the script object and one relay (the factory gets `: base(...)`'s arguments).</item>
    /// <item>The script object passes to the host as its relay (where an EnemyBase is expected); a cast back gives the script object.</item>
    /// <item>Members the script class does not have go to the relay (this.Hp, bare Hp, this.Fire()); `base.M(..)` calls the relay's `BaseM(..)`.</item>
    /// <item>The relay's overrides call the script's method of that name when the class has one
    /// (<see cref="ScriptRelays.Find{TDelegate}"/>: its delegate takes the script object first), else the base's.</item>
    /// </list>
    /// </summary>
    public interface IScriptRelay
    {
        ScriptObject Script { get; }
    }

    public static class ScriptRelays
    {
        static readonly List<Func<ScriptObject, object?[], object>> Factories = new List<Func<ScriptObject, object?[], object>>();

        // the id of each factory key (the host's make delegate, a closed generic relay type): an engine made again registers
        // the same factories again, and the ids are in compiled code (kept for good), so the same key gets the same id
        static readonly Dictionary<object, int> Ids = new Dictionary<object, int>();

        internal static int Add(object key, Func<ScriptObject, object?[], object> make)
        {
            lock (Factories)
            {
                if (Ids.TryGetValue(key, out int id)) return id;
                Factories.Add(make);
                Ids[key] = id = Factories.Count - 1;
                return id;
            }
        }

        /// <summary>The relay of a new script object (the code a script class's constructor starts with).</summary>
        // ScriptProgram.Attach: the relay the host made, and the object whose constructor takes it (a `new` in a field
        // initializer of that class makes its own)
        [ThreadStatic] internal static object? Pending;
        [ThreadStatic] internal static ScriptObject? PendingFor;

        public static object Make(int id, object self, object?[] args)
        {
            if (Pending is object p && ReferenceEquals(PendingFor, self)) { Pending = null; PendingFor = null; return p; }
            Func<ScriptObject, object?[], object> make;
            lock (Factories) make = Factories[id];
            return make((ScriptObject)self, args);
        }

        /// <summary>`x.GetType()` in a script: a script object's class (its Name is the class name), else x.GetType().</summary>
        public static Type TypeOf(object o) => o is ScriptObject so ? so.Type.StaticType : o.GetType();
        /// <summary>`x.GetHashCode()` / `x.Equals(y)` of a script object whose class does not declare them (object's: the reference).</summary>
        public static int HashOf(object o) => o.GetHashCode();
        public static bool EqualsOf(object o, object? other) => o.Equals(other);

        /// <summary>A relay's script object (a cast from the host type back to the script class); others as they are.</summary>
        public static object? Unwrap(object? o) => o is IScriptRelay r ? r.Script : o;

        /// <summary>
        /// The script method name of o's class (or a script base), as a TDelegate whose first parameter is the object
        /// (Func&lt;ScriptObject, int, int&gt; for `int Damage(int x)`; script classes in the signature are ScriptObject), or null.
        /// Overloads: the first declared. Cached per class.
        /// </summary>
        public static TDelegate? Find<TDelegate>(ScriptObject o, string name) where TDelegate : Delegate
        {
            var t = o.Type;
            var cache = t.RelayMethods ??= new Dictionary<(string, Type), Delegate?>();
            Delegate? d;
            lock (cache)
                if (!cache.TryGetValue((name, typeof(TDelegate)), out d))
                {
                    // the nearest class declaring it with that delegate type (an overload of another signature is not it)
                    for (var k = t; k != null && d == null; k = k.Base)
                        for (int i = 0; i < k.DeclNames.Length; i++)
                            if (k.DeclNames[i] == name && k.Methods[i] is TDelegate m) { d = m; break; }
                    cache[(name, typeof(TDelegate))] = d;
                }
            return (TDelegate?)d;
        }
    }
}
#endif
