using System;

namespace SlimCs
{
    /// <summary>
    /// Asks SlimCs.Generator to emit fast wrappers for the public members of <paramref name="type"/>
    /// (and, for unmanaged structs, the exact layout). They are registered at startup (no call needed).
    /// <code>[assembly: SlimCs.SlimCsExport(typeof(UnityEngine.Vector3))]</code>
    /// </summary>
    [AttributeUsage(AttributeTargets.Assembly, AllowMultiple = true)]
    public sealed class SlimCsExportAttribute : Attribute
    {
        public Type Type { get; }
        public SlimCsExportAttribute(Type type) { Type = type; }
    }
}
