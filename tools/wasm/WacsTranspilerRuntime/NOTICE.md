# WacsTranspilerRuntime

The runtime part of `WACS.Transpiler.Lib` 0.12.12: the classes a WACS-transpiled assembly calls at run time.
They are extracted from https://github.com/kelnishi/WACS (commit cad6530, Apache-2.0, (c) 2026 Kelvin Nishikawa):

- `ThinContext.cs`, `ModuleInit.cs` and `TypedDelegateInvoker.cs` are copied unchanged from `Wacs.Transpiler/Wacs.Transpiler.Lib/AOT/`.
- `MemoryHelpers.cs`, `BulkHelpers.cs` and `NanHelpers.cs` are the helper classes cut out of `AOT/Emitters/{Memory,Bulk,Numeric}Emitter.cs`.
  The IL emitters themselves are left out.

`NetStandardCompat.cs` is ours. It holds stand-ins for the .NET 7+ APIs that transpiled code calls
(`RuntimeHelpers.CreateSpan`, `RuntimeHelpers.TryEnsureSufficientExecutionStack`, `Math.CopySign`).
`../WacsNetStandard` rewrites the calls to these.

The project builds for netstandard2.1 under the original assembly name and version, so transpiled assemblies bind to it
in Unity (IL2CPP).
