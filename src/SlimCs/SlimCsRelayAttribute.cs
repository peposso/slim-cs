using System;

namespace SlimCs
{
    /// <summary>
    /// Asks SlimCs.Generator to write a relay for <paramref name="type"/> (a class, abstract or not, or an interface) so
    /// scripts can derive from it: <c>SlimCs.Generated.Relay_Name</c>, and <c>SlimCs.Generated.SlimCsRelays.Register(engine)</c>
    /// that registers them all (SlimScript.AddRelay). Types the host makes itself (MonoBehaviour) take a hand-written relay
    /// and ScriptProgram.Attach instead.
    /// <para><c>typeof(IEqualityComparer&lt;&gt;)</c> (an open generic type) asks for one generic relay class
    /// (<c>Relay_IEqualityComparer&lt;T&gt;</c>) that SlimScript closes over the construction a script lists
    /// (<c>class ByName : IEqualityComparer&lt;Person&gt;</c>; AddRelay(Type, Type)). <c>typeof(IEqualityComparer&lt;int&gt;)</c>
    /// (a construction) asks for that one only, as a plain class (no closing at run time: what an AOT build wants for a
    /// value type argument).</para>
    /// <code>[assembly: SlimCs.SlimCsRelay(typeof(Enemy))]</code>
    /// </summary>
    [AttributeUsage(AttributeTargets.Assembly, AllowMultiple = true)]
    public sealed class SlimCsRelayAttribute : Attribute
    {
        public Type Type { get; }
        public SlimCsRelayAttribute(Type type) { Type = type; }
    }
}
