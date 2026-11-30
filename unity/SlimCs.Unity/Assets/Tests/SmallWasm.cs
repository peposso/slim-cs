// Loop / Fib / Call of the engine comparison as WebAssembly, run by WACS (pure C# wasm interpreter) in its fastest
// interpreter mode (the switch runtime with super-instructions). The module is hand-assembled: tools/wasm/small_wasm.py.
using System;
using System.IO;
using Wacs.Core;
using Wacs.Core.Runtime;

namespace SlimCs.Workloads
{
    public static class SmallWasm
    {
        public sealed class Exports { public Func<int, Value> Loop, Fib; public Func<float, Value> G; }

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
            };
        }

        const string Wasm = "AGFzbQEAAAABCwJgAX8Bf2ABfQF9AwQDAAABBxIDBGxvb3AAAANmaWIAAQFnAAIKZgMmAQJ/AkADQCACIABODQEgASACQQdxaiEBIAJBAWohAgwACwsgAQsvAQR/QQEhAgJAA0AgAyAATg0BIAEgAmohBCACIQEgBCECIANBAWohAwwACwsgAQsNACAAIACUQwAAgD+SCw==";
    }
}
