// Recognized by IL2CPP by name; defining it here keeps the runtime free of Unity references.
namespace Unity.IL2CPP.CompilerServices
{
    internal enum Option { NullChecks = 1, ArrayBoundsChecks = 2, DivideByZeroChecks = 3 }

    [System.AttributeUsage(System.AttributeTargets.Class | System.AttributeTargets.Struct | System.AttributeTargets.Method | System.AttributeTargets.Property, Inherited = false, AllowMultiple = true)]
    internal sealed class Il2CppSetOptionAttribute : System.Attribute
    {
        public Option Option { get; }
        public object Value { get; }
        public Il2CppSetOptionAttribute(Option option, object value) { Option = option; Value = value; }
    }
}

namespace SlimCs
{
    // Kept out of Vm.Exec so it has no string literals (avoids IL2CPP's per-call metadata init check).
    internal static class VmHelpers
    {
        public static string BoolToString(int v) => v != 0 ? "True" : "False";
        public static void BadOpcode(int op) => throw new System.InvalidOperationException("bad opcode " + op);
    }
}
