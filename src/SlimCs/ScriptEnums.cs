using System.Collections.Generic;

namespace SlimCs
{
    /// <summary>Script enums are ints; their names for ToString / string / object (Compiler.EmitEnumName). No static fields (IL2CPP class-init checks).</summary>
    public static class ScriptEnums
    {
        public static string Name(Dictionary<int, string> names, int value) => names.TryGetValue(value, out var s) ? s : value.ToString();
    }
}
