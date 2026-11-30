using System.Text;
using Microsoft.CodeAnalysis;

namespace SlimCs.Generator
{
    /// <summary>The attributes that run a generated AutoRegister at startup, for what the compilation has.</summary>
    static class Startup
    {
        public static void Attributes(Compilation c, StringBuilder src)
        {
            // Unity (players, IL2CPP, the editor's play mode): before the first scene loads; the attribute also keeps it from stripping
            if (c.GetTypeByMetadataName("UnityEngine.RuntimeInitializeOnLoadMethodAttribute") != null)
            {
                src.AppendLine("        [global::UnityEngine.RuntimeInitializeOnLoadMethod(global::UnityEngine.RuntimeInitializeLoadType.SubsystemRegistration)]");
                return;
            }
            // .NET: when the assembly loads (Unity's mscorlib has the attribute, internal)
            if (c.GetTypeByMetadataName("System.Runtime.CompilerServices.ModuleInitializerAttribute") is INamedTypeSymbol mi && c.IsSymbolAccessibleWithin(mi, c.Assembly))
                src.AppendLine("        [global::System.Runtime.CompilerServices.ModuleInitializer]");
        }
    }
}
