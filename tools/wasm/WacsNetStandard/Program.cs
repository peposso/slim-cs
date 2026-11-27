// Makes a WACS-transpiled assembly (net9) loadable on netstandard2.1 / Unity IL2CPP:
//   - the System.Runtime 9.0 reference becomes netstandard 2.1
//   - calls of .NET 7+ APIs go to Wacs.Transpiler.AOT.NetStandardCompat (in the netstandard2.1 Wacs.Transpiler.Lib)
// Usage: WacsNetStandard <in.dll> <out.dll> <netstandard Wacs.Transpiler.Lib.dll>
using System;
using System.Linq;
using Mono.Cecil;
using Mono.Cecil.Cil;

var (input, output, runtime) = (args[0], args[1], args[2]);
var resolver = new DefaultAssemblyResolver();
resolver.AddSearchDirectory(System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(input)));
resolver.AddSearchDirectory(System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(runtime)));
var mod = ModuleDefinition.ReadModule(input, new ReaderParameters { AssemblyResolver = resolver, ReadingMode = ReadingMode.Immediate });
var compatAsm = AssemblyDefinition.ReadAssembly(runtime);
var compat = compatAsm.MainModule.GetType("Wacs.Transpiler.AOT.NetStandardCompat") ?? throw new Exception("NetStandardCompat not found in " + runtime);

int replaced = 0;
foreach (var t in mod.GetTypes())
    foreach (var m in t.Methods.Where(m => m.HasBody))
        foreach (var ins in m.Body.Instructions)
        {
            if (ins.Operand is not MethodReference mr) continue;
            string owner = mr.DeclaringType.FullName, name = mr.Name;
            bool hit = (owner == "System.Runtime.CompilerServices.RuntimeHelpers" && (name == "CreateSpan" || name == "TryEnsureSufficientExecutionStack"))
                    || ((owner == "System.Math" || owner == "System.MathF") && name == "CopySign");
            if (!hit) continue;
            var elem = mr is GenericInstanceMethod g ? g.ElementMethod : mr;
            var target = compat.Methods.Single(c => c.Name == name && c.Parameters.Count == elem.Parameters.Count
                && c.Parameters.Select(p => p.ParameterType.Name).SequenceEqual(elem.Parameters.Select(p => p.ParameterType.Name)));
            MethodReference imported = mod.ImportReference(target);
            if (mr is GenericInstanceMethod gi)
            {
                var ng = new GenericInstanceMethod(imported);
                foreach (var a in gi.GenericArguments) ng.GenericArguments.Add(a);
                imported = ng;
            }
            ins.Operand = imported;
            replaced++;
        }

foreach (var r in mod.AssemblyReferences.Where(r => r.Name == "System.Runtime"))
{
    r.Name = "netstandard";
    r.Version = new Version(2, 1, 0, 0);
    r.PublicKeyToken = new byte[] { 0xcc, 0x7b, 0x13, 0xff, 0xcd, 0x2d, 0xdd, 0x51 };
}
mod.Write(output);
Console.WriteLine($"{input} -> {output}: {replaced} calls redirected to NetStandardCompat; System.Runtime -> netstandard 2.1");
