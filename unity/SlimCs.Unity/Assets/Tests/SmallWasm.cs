// Loop / Fib / Float / Call of the engine comparison as WebAssembly, run by WACS (pure C# wasm interpreter) in its fastest
// interpreter mode (the switch runtime with super-instructions). The module is hand-assembled: tools/wasm/small_wasm.py.
using System;
using System.IO;
using Wacs.Core;
using Wacs.Core.Runtime;

namespace SlimCs.Workloads
{
    public static class SmallWasm
    {
        public sealed class Exports { public Func<int, Value> Loop, Fib, Float; public Func<float, Value> G; }

        public static Exports Load()
        {
            var rt = new WasmRuntime { UseSwitchRuntime = true };
            rt.ExecContext.Attributes.UseSwitchSuperInstructions = true;
            var inst = rt.InstantiateModule(BinaryModuleParser.ParseWasm(new MemoryStream(Convert.FromBase64String(Wasm))));
            rt.RegisterModule("small", inst);
            FuncAddr F(string name) => rt.TryGetExportedFunction(("small", name), out var a) ? a : throw new InvalidOperationException(name + " not exported");
            return new Exports
            {
                Loop = rt.CreateInvokerFunc<int, Value>(F("loop"), new InvokerOptions()),
                Fib = rt.CreateInvokerFunc<int, Value>(F("fib"), new InvokerOptions()),
                G = rt.CreateInvokerFunc<float, Value>(F("g"), new InvokerOptions()),
                Float = rt.CreateInvokerFunc<int, Value>(F("flt"), new InvokerOptions()),
            };
        }

        /// <summary>Parses and instantiates the long module of the compile-time comparison (25 functions; returns f(n)).</summary>
        public static Func<int, Value> LoadLong()
        {
            var rt = new WasmRuntime { UseSwitchRuntime = true };
            rt.ExecContext.Attributes.UseSwitchSuperInstructions = true;
            var inst = rt.InstantiateModule(BinaryModuleParser.ParseWasm(new MemoryStream(Convert.FromBase64String(WasmLong))));
            rt.RegisterModule("long", inst);
            if (!rt.TryGetExportedFunction(("long", "f"), out var f)) throw new InvalidOperationException("f not exported");
            return rt.CreateInvokerFunc<int, Value>(f, new InvokerOptions());
        }

        const string WasmLong = "AGFzbQEAAAABBgFgAX8BfwMaGQAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAHBQEBZgAYCqkKGS8BBH9BASECAkADQCADIABODQEgASACaiEEIAIhASAEIQIgA0EBaiEDDAALCyABCzQBBH9BASECAkADQCADIABODQEgASACaiEEIAIhASAEIQIgA0EBaiEDDAALCyABIAAQAGoLNAEEf0EBIQICQANAIAMgAE4NASABIAJqIQQgAiEBIAQhAiADQQFqIQMMAAsLIAEgABABags0AQR/QQEhAgJAA0AgAyAATg0BIAEgAmohBCACIQEgBCECIANBAWohAwwACwsgASAAEAJqCzQBBH9BASECAkADQCADIABODQEgASACaiEEIAIhASAEIQIgA0EBaiEDDAALCyABIAAQA2oLNAEEf0EBIQICQANAIAMgAE4NASABIAJqIQQgAiEBIAQhAiADQQFqIQMMAAsLIAEgABAEags0AQR/QQEhAgJAA0AgAyAATg0BIAEgAmohBCACIQEgBCECIANBAWohAwwACwsgASAAEAVqCzQBBH9BASECAkADQCADIABODQEgASACaiEEIAIhASAEIQIgA0EBaiEDDAALCyABIAAQBmoLNAEEf0EBIQICQANAIAMgAE4NASABIAJqIQQgAiEBIAQhAiADQQFqIQMMAAsLIAEgABAHags0AQR/QQEhAgJAA0AgAyAATg0BIAEgAmohBCACIQEgBCECIANBAWohAwwACwsgASAAEAhqCzQBBH9BASECAkADQCADIABODQEgASACaiEEIAIhASAEIQIgA0EBaiEDDAALCyABIAAQCWoLNAEEf0EBIQICQANAIAMgAE4NASABIAJqIQQgAiEBIAQhAiADQQFqIQMMAAsLIAEgABAKags0AQR/QQEhAgJAA0AgAyAATg0BIAEgAmohBCACIQEgBCECIANBAWohAwwACwsgASAAEAtqCzQBBH9BASECAkADQCADIABODQEgASACaiEEIAIhASAEIQIgA0EBaiEDDAALCyABIAAQDGoLNAEEf0EBIQICQANAIAMgAE4NASABIAJqIQQgAiEBIAQhAiADQQFqIQMMAAsLIAEgABANags0AQR/QQEhAgJAA0AgAyAATg0BIAEgAmohBCACIQEgBCECIANBAWohAwwACwsgASAAEA5qCzQBBH9BASECAkADQCADIABODQEgASACaiEEIAIhASAEIQIgA0EBaiEDDAALCyABIAAQD2oLNAEEf0EBIQICQANAIAMgAE4NASABIAJqIQQgAiEBIAQhAiADQQFqIQMMAAsLIAEgABAQags0AQR/QQEhAgJAA0AgAyAATg0BIAEgAmohBCACIQEgBCECIANBAWohAwwACwsgASAAEBFqCzQBBH9BASECAkADQCADIABODQEgASACaiEEIAIhASAEIQIgA0EBaiEDDAALCyABIAAQEmoLNAEEf0EBIQICQANAIAMgAE4NASABIAJqIQQgAiEBIAQhAiADQQFqIQMMAAsLIAEgABATags0AQR/QQEhAgJAA0AgAyAATg0BIAEgAmohBCACIQEgBCECIANBAWohAwwACwsgASAAEBRqCzQBBH9BASECAkADQCADIABODQEgASACaiEEIAIhASAEIQIgA0EBaiEDDAALCyABIAAQFWoLNAEEf0EBIQICQANAIAMgAE4NASABIAJqIQQgAiEBIAQhAiADQQFqIQMMAAsLIAEgABAWags0AQR/QQEhAgJAA0AgAyAATg0BIAEgAmohBCACIQEgBCECIANBAWohAwwACwsgASAAEBdqCw==";
        const string Wasm = "AGFzbQEAAAABEANgAX8Bf2ABfQF9YAF/AXwDBQQAAAECBxgEBGxvb3AAAANmaWIAAQFnAAIDZmx0AAMKogEEJgECfwJAA0AgAiAATg0BIAEgAkEHcWohASACQQFqIQIMAAsLIAELLwEEf0EBIQICQANAIAMgAE4NASABIAJqIQQgAiEBIAQhAiADQQFqIQMMAAsLIAELDQAgACAAlEMAAIA/kgs7AgF/AnxBASEBAkADQCABIABKDQEgAbchAyACRAAAAAAAAPA/IAMgA6KjoCECIAFBAWohAQwACwsgAgs=";
    }
}
