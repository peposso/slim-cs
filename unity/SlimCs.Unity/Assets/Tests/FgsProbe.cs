using System;
using System.Collections.Generic;
using System.Reflection;

namespace SlimCs.PerfTests
{
    /// <summary>
    /// Probe: does IL2CPP give every not-precompiled generic instantiation the same (fully shared) method pointer?
    /// Logs MethodInfo::methodPointer (RuntimeMethodHandle.Value points at the native MethodInfo, whose first field it is).
    /// </summary>
    public static unsafe class FgsProbe
    {
        struct S1 { public int A; }
        struct S2 { public long A; }

        static IntPtr Ptr(Type t, string name) => *(IntPtr*)t.GetMethod(name, BindingFlags.Public | BindingFlags.Instance)!.MethodHandle.Value;

        public static string Run()
        {
            var sb = new System.Text.StringBuilder();
            void Line(string label, Type t) => sb.AppendLine($"[FGS] {label,-40} MoveNext={Ptr(t, "MoveNext"):X} Current={*(IntPtr*)t.GetProperty("Current")!.GetGetMethod()!.MethodHandle.Value:X}");
            Line("Dictionary<int,int> (used natively)", typeof(Dictionary<int, int>.Enumerator));
            Line("List<int> (used natively)", typeof(List<int>.Enumerator));
            Line("Dictionary<S1,S1> (reflection only)", typeof(Dictionary<,>).MakeGenericType(typeof(S1), typeof(S1)).GetNestedType("Enumerator")!.MakeGenericType(typeof(S1), typeof(S1)));
            Line("Dictionary<S2,S1> (reflection only)", typeof(Dictionary<,>).GetNestedType("Enumerator")!.MakeGenericType(typeof(S2), typeof(S1)));
            Line("Dictionary<int,S2> (reflection only)", typeof(Dictionary<,>).GetNestedType("Enumerator")!.MakeGenericType(typeof(int), typeof(S2)));
            Line("List<S1> (reflection only)", typeof(List<>).GetNestedType("Enumerator")!.MakeGenericType(typeof(S1)));
            Line("List<S2> (reflection only)", typeof(List<>).GetNestedType("Enumerator")!.MakeGenericType(typeof(S2)));
            Line("List<string> (ref: shared code)", typeof(List<string>.Enumerator));
            Line("List<Type> (ref, reflection only)", typeof(List<>).GetNestedType("Enumerator")!.MakeGenericType(typeof(Type)));
            return sb.ToString();
        }
    }
}
