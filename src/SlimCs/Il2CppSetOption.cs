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
        // the VM runs without IL2CPP null/bounds checks: arrays are checked explicitly
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
        public static byte[] Arr(object? o) => o != null ? System.Runtime.CompilerServices.Unsafe.As<byte[]>(o) : throw new System.NullReferenceException();
        [System.Diagnostics.CodeAnalysis.DoesNotReturn]
        public static void ThrowIndex(object? a) => throw (a == null ? new System.NullReferenceException() : (System.Exception)new System.IndexOutOfRangeException());
        public static object? CastRef(object? o, System.Type t) => o == null || t.IsInstanceOfType(o) ? o : throw new System.InvalidCastException();
        public static void Throw(object? e) => throw (e as System.Exception ?? new System.NullReferenceException());
        public static void Rethrow(object? e) => System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture((System.Exception)e!).Throw();

        /// <summary>Innermost handler of the code body starting at `owner` that covers ip and accepts ex; -1 if none.</summary>
        public static int FindHandler(EhEntry[] eh, int owner, int ip, System.Exception ex)
        {
            for (int i = 0; i < eh.Length; i++)
            {
                var e = eh[i];
                if (e.Owner == owner && ip >= e.Start && ip < e.End && (e.CatchType == null || e.CatchType.IsInstanceOfType(ex))) return i;
            }
            return -1;
        }

        public static void BadOpcode(int op) => throw new System.InvalidOperationException("bad opcode " + op);
    }
}
