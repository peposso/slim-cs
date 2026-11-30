using System;
using System.Collections.Generic;

namespace SlimCs
{
    /// <summary>
    /// A relay: a host class written ahead (no code is generated at run time) that derives from a host base class
    /// (abstract or not) or implements a host interface, for script classes that list that type as their base
    /// (`class Goblin : EnemyBase`). Register it with <see cref="SlimScript.AddRelay{TBase, TRelay}(Func{ScriptObject, object[], TRelay})"/>.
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

        internal static int Add(Func<ScriptObject, object?[], object> make)
        {
            lock (Factories) { Factories.Add(make); return Factories.Count - 1; }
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
            var cache = t.RelayMethods ??= new Dictionary<string, Delegate?>();
            Delegate? d;
            lock (cache)
                if (!cache.TryGetValue(name, out d))
                {
                    var owner = t.MethodOwner(name);
                    d = owner == null ? null : ScriptType.VirtualOf(o, name);
                    cache[name] = d;
                }
            return d as TDelegate ?? (d == null ? null : throw new SlimCsException($"{t.Name}.{name} は {typeof(TDelegate).Name} ではありません ({d.GetType().Name})", -1));
        }
    }
}
