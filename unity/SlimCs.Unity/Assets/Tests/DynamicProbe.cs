#if NET_4_6 || NET_UNITY_4_8
using System.Collections.Generic;
using System.Dynamic;

namespace SlimCs.PerfTests
{
    /// <summary>
    /// Does C# `dynamic` work on IL2CPP? The runtime binder (Microsoft.CSharp) builds expression trees per call site;
    /// on IL2CPP Expression.Compile falls back to the interpreter. Needs API Compatibility Level = .NET Framework.
    /// A stand-in for a script object: members are looked up by name (as a ScriptObject would).
    /// </summary>
    public sealed class DynProbe : DynamicObject
    {
        readonly Dictionary<string, object?> _f = new Dictionary<string, object?> { ["Hp"] = 100, ["Name"] = "" };
        public override bool TryGetMember(GetMemberBinder b, out object? result) => _f.TryGetValue(b.Name, out result);
        public override bool TrySetMember(SetMemberBinder b, object? value) { _f[b.Name] = value; return true; }
        public override bool TryInvokeMember(InvokeMemberBinder b, object?[] args, out object? result)
        {
            if (b.Name == "Damage") { _f["Hp"] = (int)_f["Hp"]! - (int)args[0]!; result = _f["Hp"]; return true; }
            result = null; return false;
        }
    }

    public static class DynamicBench
    {
        public static long Run(int n)
        {
            dynamic d = new DynProbe();
            long s = 0;
            for (int i = 0; i < n; i++)
            {
                // results taken as object (dynamic -> object needs no convert binder), then plain casts
                d.Hp = 100;
                d.Name = "slime";
                object hp = d.Damage(i & 7);
                object name = d.Name;
                s += (int)hp + ((string)name).Length;
            }
            dynamic e = new ExpandoObject();
            e.X = 3;
            object x = e.X;
            s += (int)x;
            return s;
        }
    }
}
#endif
