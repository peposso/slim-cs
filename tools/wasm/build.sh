#!/bin/sh
# Builds miniray_step.wasm (embedded as base64 in bench/SlimCs.Benchmarks/MiniRayWasm.cs).
# Needs clang with the wasm32 target + wasi-sdk 34's wasi-sysroot and libclang_rt (GitHub WebAssembly/wasi-sdk releases).
# SDK=<dir with wasi-sysroot-34.0 and libclang_rt-34.0>
clang --sysroot=$SDK/wasi-sysroot-34.0 --target=wasm32-wasip1 -O3 -ffast-math -nostartfiles -nodefaultlibs \
  -Wl,--no-entry -Wl,--export=run -o miniray_step.wasm miniray_step.c -lc -lm \
  $SDK/libclang_rt-34.0/wasm32-unknown-wasip1/libclang_rt.builtins.a

# MiniRayLinked.dll: the same module transpiled to a .NET assembly by WACS (CoreCLR bench only; its runtime
# Wacs.Transpiler.Lib targets net9.0 and needs System.Runtime.Intrinsics / System.Text.Json, so Unity cannot load it).
#   dotnet tool install WACS.Cli --tool-path <dir>    (1.10.1)
#   wacs build miniray_step.wasm -o MiniRayLinked.dll --namespace MiniRayAot --module MiniRayLinked --assembly-name MiniRayLinked --emission aot-linked

# netstandard/MiniRayLinked.dll: the transpiled assembly rewritten for netstandard2.1 / Unity IL2CPP
# (System.Runtime 9 -> netstandard 2.1; .NET 7+ API calls -> NetStandardCompat in WacsTranspilerRuntime):
#   dotnet build WacsTranspilerRuntime -c Release
#   dotnet run --project WacsNetStandard -c Release -- MiniRayLinked.dll netstandard/MiniRayLinked.dll \
#     WacsTranspilerRuntime/bin/Release/netstandard2.1/Wacs.Transpiler.Lib.dll
