#!/bin/sh
# Builds miniray_step.wasm (embedded as base64 in bench/SlimCs.Benchmarks/MiniRayWasm.cs).
# Needs clang with the wasm32 target + wasi-sdk 34's wasi-sysroot and libclang_rt (GitHub WebAssembly/wasi-sdk releases).
# SDK=<dir with wasi-sysroot-34.0 and libclang_rt-34.0>
clang --sysroot=$SDK/wasi-sysroot-34.0 --target=wasm32-wasip1 -O3 -ffast-math -nostartfiles -nodefaultlibs \
  -Wl,--no-entry -Wl,--export=run -o miniray_step.wasm miniray_step.c -lc -lm \
  $SDK/libclang_rt-34.0/wasm32-unknown-wasip1/libclang_rt.builtins.a
