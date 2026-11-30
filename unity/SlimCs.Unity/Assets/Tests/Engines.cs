using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Lua;
using Jint;

namespace SlimCs.PerfTests
{
    /// <summary>
    /// Same workloads on other script engines. Notes on fairness:
    /// - Lua (5.2/5.3) and JS have no int32: Fib overflows differently (not asserted), Loop uses `i % 8` in Lua 5.2.
    /// - YukataScript: no cast syntax and `&` returns 0, so Loop uses `i % 8` and Float uses a double counter with temporaries.
    /// - Calls from C# use each engine's cheapest public path (xLua: raw Lua C API, no boxing).
    /// </summary>
    public static class Engines
    {
        const int CallCount = 1_000_000;
        static int _sinkI;
        static double _sinkD;

        public static IEnumerable<KeyValuePair<string, Func<Action>>> All(int n, int loopExpected, double floatExpected)
        {
            // ---- YukataScript ----
            yield return new("Loop.YukataScript", () => Ys(n, "sum = 0\nfor i in ..n {\n sum += i % 8\n}", loopExpected));
            yield return new("Fib.YukataScript", () => Ys(n, "a := 0\nb := 1\nfor i in ..n {\n t := a + b\n a = b\n b = t\n}\nsum = a", null));
            yield return new("Float.YukataScript", () => YsFloat(n, floatExpected));
            yield return new("Vector3.YukataScript", YsVector3);

            // ---- xLua (native Lua 5.3) ----
            yield return new("Loop.xLua", () => XLuaInt(n, "function f(n) local s = 0 for i = 0, n - 1 do s = s + (i & 7) end return s end", loopExpected));
            yield return new("Fib.xLua", () => XLuaInt(n, "function f(n) local a, b = 0, 1 for i = 0, n - 1 do local t = a + b a = b b = t end return a end", null));
            yield return new("Float.xLua", () => XLuaDouble(n, "function f(n) local s = 0.0 for i = 1, n do local x = i + 0.0 s = s + 1.0 / (x * x) end return s end", floatExpected));
            yield return new("Call.xLua", XLuaCall);

            // ---- Lua-CSharp (C# Lua 5.2) ----
            yield return new("Loop.LuaCSharp", () => LuaCs(n, "return function(n) local s = 0 for i = 0, n - 1 do s = s + i % 8 end return s end", loopExpected));
            yield return new("Fib.LuaCSharp", () => LuaCs(n, "return function(n) local a, b = 0, 1 for i = 0, n - 1 do local t = a + b a = b b = t end return a end", null));
            yield return new("Float.LuaCSharp", () => LuaCs(n, "return function(n) local s = 0.0 for i = 1, n do local x = i s = s + 1.0 / (x * x) end return s end", floatExpected));

            // ---- MoonSharp (C# Lua 5.2; NuGet MoonSharp 2.0.0 lib/net40-client, unmodified, BSD 3-Clause) ----
            yield return new("Loop.MoonSharp", () => Moon(n, "return function(n) local s = 0 for i = 0, n - 1 do s = s + i % 8 end return s end", loopExpected));
            yield return new("Fib.MoonSharp", () => Moon(n, "return function(n) local a, b = 0, 1 for i = 0, n - 1 do local t = a + b a = b b = t end return a end", null));
            yield return new("Float.MoonSharp", () => Moon(n, "return function(n) local s = 0.0 for i = 1, n do local x = i s = s + 1.0 / (x * x) end return s end", floatExpected));
            yield return new("Call.MoonSharp", MoonCall);

            // ---- Jint (C# JS) ----
            yield return new("Loop.Jint", () => Jint(n, "function f(n) { let s = 0; for (let i = 0; i < n; i++) s += i & 7; return s; }", loopExpected));
            yield return new("Fib.Jint", () => Jint(n, "function f(n) { let a = 0, b = 1; for (let i = 0; i < n; i++) { const t = (a + b) | 0; a = b; b = t; } return a; }", null));
            yield return new("Call.YukataScript", YsCall);
            yield return new("Call.LuaCSharp", LuaCsCall);
            yield return new("Call.Jint", JintCall);
            // ---- PuerTS (QuickJS, P/Invoke backend) ----
            yield return new("Loop.PuerTS", () => Puer(n, "fLoop", "globalThis.fLoop = function(n) { let s = 0; for (let i = 0; i < n; i++) s += i & 7; return s; }", loopExpected));
            yield return new("Fib.PuerTS", () => Puer(n, "fFib", "globalThis.fFib = function(n) { let a = 0, b = 1; for (let i = 0; i < n; i++) { const t = (a + b) | 0; a = b; b = t; } return a; }", null));
            yield return new("Float.PuerTS", () => Puer(n, "fFloat", "globalThis.fFloat = function(n) { let s = 0; for (let i = 1; i <= n; i++) { const x = i; s += 1 / (x * x); } return s; }", floatExpected));
            yield return new("Call.PuerTS", PuerCall);

            // ---- WACS (WebAssembly, pure C# interpreter; SmallWasm.cs) ----
            yield return new("Loop.WACS", () => { var w = SmallWasm(); Assert.AreEqual(loopExpected, (int)w.Loop(n)); return () => _sinkI = w.Loop(n); });
            yield return new("Fib.WACS", () => { var w = SmallWasm(); return () => _sinkI = w.Fib(n); });
            yield return new("Float.WACS", () => { var w = SmallWasm(); Assert.AreEqual(floatExpected, (double)w.Float(n), 1e-9); return () => _sinkD = w.Float(n); });
            yield return new("Call.WACS", () => { var g = SmallWasm().G; return CallFunc(x => g(x)); });

            // ---- expression-only engines (loop stays in C#) ----
            yield return new("Call.DynamicExpresso", () => CallFunc(new DynamicExpresso.Interpreter().ParseAsDelegate<Func<float, float>>("x * x + 1", "x")));
            yield return new("Call.Expression", () =>
            {
                var x = System.Linq.Expressions.Expression.Parameter(typeof(float), "x");
                var body = System.Linq.Expressions.Expression.Add(System.Linq.Expressions.Expression.Multiply(x, x), System.Linq.Expressions.Expression.Constant(1f));
                return CallFunc(System.Linq.Expressions.Expression.Lambda<Func<float, float>>(body, x).Compile(preferInterpretation: true));
            });

            // ---- compile time: the Fib function of each engine, compiled CompileCount times per run ----
            yield return new("Compile.SlimCs", () => Compile(() => SlimScript.Compile<int, int>("n", "int a = 0, b = 1; for (int i = 0; i < n; i++) { int t = a + b; a = b; b = t; } a")));
            yield return new("Compile.xLua", () =>
            {
                var L = XLuaState("");
                return Compile(() => { XLua.LuaDLL.Lua.luaL_loadbuffer(L, FibLua, "fib"); XLua.LuaDLL.Lua.lua_settop(L, -2); });
            });
            yield return new("Compile.YukataScript", () => Compile(() =>
            {
                var vm = new YS.VM.VirtualMachine(64, 64, 64);
                vm.AddVariable("n", new YS.Variable<int>(0));
                vm.AddVariable("sum", new YS.Variable<int>(0));
                new YS.VM.Compiler { SourceCode = "a := 0\nb := 1\nfor i in ..n {\n t := a + b\n a = b\n b = t\n}\nsum = a" }.Compile(vm);
            }));
            yield return new("Compile.LuaCSharp", () => { var st = LuaState.Create(); return Compile(() => st.Load(FibLua.AsSpan(), "fib")); });
            yield return new("Compile.MoonSharp", () => { var sc = new MoonSharp.Interpreter.Script(); return Compile(() => sc.LoadString(FibLua)); });
            yield return new("Compile.Jint", () => Compile(() => Engine.PrepareScript("function f(n) { let a = 0, b = 1; for (let i = 0; i < n; i++) { const t = (a + b) | 0; a = b; b = t; } return a; }")));
            yield return new("Compile.Expression", () => Compile(() => ExprLoop(true)));
            yield return new("Compile.WACS", () => Compile(() => SlimCs.Workloads.SmallWasm.Load()));

            // ---- compile time of a longer script: LongCount functions like Fib (Fk calls Fk-1), compiled LongRuns times per run ----
            yield return new("CompileLong.SlimCs", () => CompileLong(() => SlimScript.Compile<int, int>("n", LongCs)));
            yield return new("CompileLong.xLua", () =>
            {
                var L = XLuaState("");
                return CompileLong(() => { XLua.LuaDLL.Lua.luaL_loadbuffer(L, LongLua, "long"); XLua.LuaDLL.Lua.lua_settop(L, -2); });
            });
            yield return new("CompileLong.YukataScript", () => CompileLong(() =>
            {
                var vm = new YS.VM.VirtualMachine(1024, 1024, 1024);
                vm.AddVariable("n", new YS.Variable<int>(0));
                vm.AddVariable("sum", new YS.Variable<int>(0));
                new YS.VM.Compiler { SourceCode = LongYs }.Compile(vm);
            }));
            yield return new("CompileLong.LuaCSharp", () => { var st = LuaState.Create(); return CompileLong(() => st.Load(LongLua.AsSpan(), "long")); });
            yield return new("CompileLong.MoonSharp", () => { var sc = new MoonSharp.Interpreter.Script(); return CompileLong(() => sc.LoadString(LongLua)); });
            yield return new("CompileLong.Jint", () => CompileLong(() => Engine.PrepareScript(LongJs)));
            yield return new("CompileLong.WACS", () => { Assert.AreEqual(LongCount * 55, (int)SlimCs.Workloads.SmallWasm.LoadLong()(10)); return CompileLong(() => SlimCs.Workloads.SmallWasm.LoadLong()); });
            yield return new("CompileLong.Expression", () => CompileLong(() => { for (int k = 0; k < LongCount; k++) _sinkO = ExprLoop(true); }));

            // System.Data: a computed column y = x * x + 1; each call writes x and reads y
            yield return new("Call.DataTable", DataTableCall);
            // Unity's SendMessage: calls a component's method by name (reflection); the result comes back through a field
            yield return new("Call.SendMessage", SendMessageCall);

            // Expression.Compile with loops (Expression.Loop / Block); IL2CPP has no JIT, so it runs in the expression interpreter
            yield return new("Loop.Expression", () => { var f = ExprLoop(false); Assert.AreEqual(loopExpected, f(n)); return () => _sinkI = f(n); });
            yield return new("Fib.Expression", () => { var f = ExprLoop(true); return () => _sinkI = f(n); });
            yield return new("Float.Expression", () => { var f = ExprFloat(); Assert.AreEqual(floatExpected, f(n), 1e-9); return () => _sinkD = f(n); });

            yield return new("Float.Jint", () => Jint(n, "function f(n) { let s = 0; for (let i = 1; i <= n; i++) { const x = i; s += 1 / (x * x); } return s; }", floatExpected));
        }

        // ---------------- YukataScript ----------------

        static Action Ys(int n, string src, int? expected)
        {
            var vm = new YS.VM.VirtualMachine(64, 64, 64);
            var nv = new YS.Variable<int>(n);
            var sum = new YS.Variable<int>(0);
            vm.AddVariable("n", nv);
            vm.AddVariable("sum", sum);
            new YS.VM.Compiler { SourceCode = src }.Compile(vm);
            vm.Process();
            if (expected.HasValue) Assert.AreEqual(expected.Value, sum.value);
            return () => { vm.Process(); _sinkI = sum.value; };
        }

        static Action YsFloat(int n, double expected)
        {
            var vm = new YS.VM.VirtualMachine(64, 64, 64);
            var s = new YS.Variable<double>(0);
            vm.AddVariable("n", new YS.Variable<int>(n));
            vm.AddVariable("s", s);
            vm.AddVariable("x", new YS.Variable<double>(0));
            vm.AddVariable("y", new YS.Variable<double>(0));
            // `s += 1.0 / (x * x)` and `:=` doubles throw NullReferenceException in YS; split into temporaries
            new YS.VM.Compiler { SourceCode = "s = 0.0\nx = 1.0\nfor i in ..n {\n y = x * x\n y = 1.0 / y\n s += y\n x += 1.0\n}" }.Compile(vm);
            vm.Process();
            Assert.AreEqual(expected, s.value, 1e-9);
            return () => { vm.Process(); _sinkD = s.value; };
        }

        static Action YsVector3()
        {
            YS.Generated.Wrapper.Init();
            var vm = new YS.VM.VirtualMachine(64, 64, 64);
            var p = new YS.Variable<UnityEngine.Vector3>(default);
            vm.AddVariable("n", new YS.Variable<int>(100_000));
            vm.AddVariable("v", new YS.Variable<UnityEngine.Vector3>(UnityEngine.Vector3.one));
            vm.AddVariable("p", p);
            vm.AddVariable("d", new YS.Variable<UnityEngine.Vector3>(default));
            new YS.VM.Compiler { SourceCode = "using UnityEngine\np = Vector3.zero\nd = v\nfor i in ..n {\n p += d * 0.5f\n d.y -= 0.01f\n}" }.Compile(vm);
            return () => { vm.Process(); _sinkV = p.value; };
        }

        static UnityEngine.Vector3 _sinkV;

        static Action YsCall()
        {
            var vm = new YS.VM.VirtualMachine(64, 64, 64);
            var x = new YS.Variable<float>(0);
            var r = new YS.Variable<float>(0);
            vm.AddVariable("x", x);
            vm.AddVariable("r", r);
            new YS.VM.Compiler { SourceCode = "r = x * x + 1.0f" }.Compile(vm);
            return () =>
            {
                float s = 0;
                for (int i = 0; i < CallCount; i++) { x.value = i; vm.Process(); s += r.value; }
                _sinkD = s;
            };
        }

        // ---------------- xLua ----------------

        static XLua.LuaEnv _xlua;

        static IntPtr XLuaState(string src)
        {
            _xlua ??= new XLua.LuaEnv();
            _xlua.DoString(src);
            return _xlua.L; // internal; exposed via InternalsVisibleTo (ThirdParty/XLua/AssemblyInfo.SlimCs.cs)
        }

        static Action XLuaInt(int n, string src, int? expected)
        {
            var L = XLuaState(src);
            int Run()
            {
                XLua.LuaDLL.Lua.xlua_getglobal(L, "f");
                XLua.LuaDLL.Lua.xlua_pushinteger(L, n);
                XLua.LuaDLL.Lua.lua_pcall(L, 1, 1, 0);
                int r = XLua.LuaDLL.Lua.xlua_tointeger(L, -1);
                XLua.LuaDLL.Lua.lua_settop(L, -2);
                return r;
            }
            if (expected.HasValue) Assert.AreEqual(expected.Value, Run());
            return () => _sinkI = Run();
        }

        static Action XLuaDouble(int n, string src, double expected)
        {
            var L = XLuaState(src);
            double Run()
            {
                XLua.LuaDLL.Lua.xlua_getglobal(L, "f");
                XLua.LuaDLL.Lua.xlua_pushinteger(L, n);
                XLua.LuaDLL.Lua.lua_pcall(L, 1, 1, 0);
                double r = XLua.LuaDLL.Lua.lua_tonumber(L, -1);
                XLua.LuaDLL.Lua.lua_settop(L, -2);
                return r;
            }
            Assert.AreEqual(expected, Run(), 1e-9);
            return () => _sinkD = Run();
        }

        static Action XLuaCall()
        {
            var L = XLuaState("function g(x) return x * x + 1 end");
            return () =>
            {
                double s = 0;
                for (int i = 0; i < CallCount; i++)
                {
                    XLua.LuaDLL.Lua.xlua_getglobal(L, "g");
                    XLua.LuaDLL.Lua.lua_pushnumber(L, i);
                    XLua.LuaDLL.Lua.lua_pcall(L, 1, 1, 0);
                    s += XLua.LuaDLL.Lua.lua_tonumber(L, -1);
                    XLua.LuaDLL.Lua.lua_settop(L, -2);
                }
                _sinkD = s;
            };
        }

        // ---------------- PuerTS ----------------

        static Puerts.ScriptEnv _puer;

        static Action Puer(int n, string name, string src, double? expected)
        {
            _puer ??= new Puerts.ScriptEnv(new Puerts.BackendQuickJS());
            _puer.Eval(src);
            var call = $"{name}({n})";
            double Run() => _puer.Eval<double>(call);
            if (expected.HasValue) Assert.AreEqual(expected.Value, Run(), 1e-9);
            return () => _sinkD = Run();
        }

        static Action PuerCall()
        {
            _puer ??= new Puerts.ScriptEnv(new Puerts.BackendQuickJS());
            return CallFunc(_puer.Eval<Func<float, float>>("(x) => x * x + 1"));
        }

        static Action CallFunc(Func<float, float> f)
        {
            Assert.AreEqual(10f, f(3));
            return () =>
            {
                float s = 0;
                for (int i = 0; i < CallCount; i++) s += f(i);
                _sinkD = s;
            };
        }

        // ---------------- Lua-CSharp ----------------

        static Action LuaCs(int n, string src, double? expected)
        {
            var state = LuaState.Create();
            var f = state.DoStringAsync(src).AsTask().Result[0];
            double Run() => state.CallAsync(f, new LuaValue[] { n }).AsTask().Result[0].Read<double>();
            if (expected.HasValue) Assert.AreEqual(expected.Value, Run(), 1e-9);
            return () => _sinkD = Run();
        }

        static Action LuaCsCall()
        {
            var state = LuaState.Create();
            var f = state.DoStringAsync("return function(x) return x * x + 1 end").AsTask().Result[0];
            var args = new LuaValue[1];
            return () =>
            {
                double s = 0;
                for (int i = 0; i < CallCount; i++) { args[0] = i; s += state.CallAsync(f, args).AsTask().Result[0].Read<double>(); }
                _sinkD = s;
            };
        }

        // ---------------- MoonSharp ----------------

        static Action Moon(int n, string src, double? expected)
        {
            var script = new MoonSharp.Interpreter.Script();
            var f = script.DoString(src);
            var arg = MoonSharp.Interpreter.DynValue.NewNumber(n);
            double Run() => script.Call(f, arg).Number;
            if (expected.HasValue) Assert.AreEqual(expected.Value, Run(), 1e-9);
            return () => _sinkD = Run();
        }

        static Action MoonCall()
        {
            var script = new MoonSharp.Interpreter.Script();
            var f = script.DoString("return function(x) return x * x + 1 end");
            return () =>
            {
                double s = 0;
                for (int i = 0; i < CallCount; i++) s += script.Call(f, MoonSharp.Interpreter.DynValue.NewNumber(i)).Number;
                _sinkD = s;
            };
        }

        static SlimCs.Workloads.SmallWasm.Exports _wasm;
        static SlimCs.Workloads.SmallWasm.Exports SmallWasm() => _wasm ??= SlimCs.Workloads.SmallWasm.Load();

        // ---------------- Expression trees ----------------

        /// <summary>fib: a, b = b, a + b n times (returns a); otherwise s += i &amp; 7 for i &lt; n.</summary>
        static Func<int, int> ExprLoop(bool fib)
        {
            var n = System.Linq.Expressions.Expression.Parameter(typeof(int), "n");
            var i = System.Linq.Expressions.Expression.Variable(typeof(int), "i");
            var a = System.Linq.Expressions.Expression.Variable(typeof(int), "a");
            var b = System.Linq.Expressions.Expression.Variable(typeof(int), "b");
            var t = System.Linq.Expressions.Expression.Variable(typeof(int), "t");
            var brk = System.Linq.Expressions.Expression.Label("brk");
            System.Linq.Expressions.Expression step = fib
                ? System.Linq.Expressions.Expression.Block(
                    System.Linq.Expressions.Expression.Assign(t, System.Linq.Expressions.Expression.Add(a, b)),
                    System.Linq.Expressions.Expression.Assign(a, b),
                    System.Linq.Expressions.Expression.Assign(b, t))
                : System.Linq.Expressions.Expression.AddAssign(a, System.Linq.Expressions.Expression.And(i, System.Linq.Expressions.Expression.Constant(7)));
            var body = System.Linq.Expressions.Expression.Block(new[] { i, a, b, t },
                System.Linq.Expressions.Expression.Assign(b, System.Linq.Expressions.Expression.Constant(1)),
                System.Linq.Expressions.Expression.Loop(
                    System.Linq.Expressions.Expression.IfThenElse(
                        System.Linq.Expressions.Expression.LessThan(i, n),
                        System.Linq.Expressions.Expression.Block(step, System.Linq.Expressions.Expression.PreIncrementAssign(i)),
                        System.Linq.Expressions.Expression.Break(brk)),
                    brk),
                a);
            return System.Linq.Expressions.Expression.Lambda<Func<int, int>>(body, n).Compile(preferInterpretation: true);
        }

        /// <summary>s += 1.0 / (x * x) for x = 1..n.</summary>
        static Func<int, double> ExprFloat()
        {
            var n = System.Linq.Expressions.Expression.Parameter(typeof(int), "n");
            var i = System.Linq.Expressions.Expression.Variable(typeof(int), "i");
            var s = System.Linq.Expressions.Expression.Variable(typeof(double), "s");
            var x = System.Linq.Expressions.Expression.Variable(typeof(double), "x");
            var brk = System.Linq.Expressions.Expression.Label("brk");
            var body = System.Linq.Expressions.Expression.Block(new[] { i, s, x },
                System.Linq.Expressions.Expression.Assign(i, System.Linq.Expressions.Expression.Constant(1)),
                System.Linq.Expressions.Expression.Loop(
                    System.Linq.Expressions.Expression.IfThenElse(
                        System.Linq.Expressions.Expression.LessThanOrEqual(i, n),
                        System.Linq.Expressions.Expression.Block(
                            System.Linq.Expressions.Expression.Assign(x, System.Linq.Expressions.Expression.Convert(i, typeof(double))),
                            System.Linq.Expressions.Expression.AddAssign(s, System.Linq.Expressions.Expression.Divide(
                                System.Linq.Expressions.Expression.Constant(1.0), System.Linq.Expressions.Expression.Multiply(x, x))),
                            System.Linq.Expressions.Expression.PreIncrementAssign(i)),
                        System.Linq.Expressions.Expression.Break(brk)),
                    brk),
                s);
            return System.Linq.Expressions.Expression.Lambda<Func<int, double>>(body, n).Compile(preferInterpretation: true);
        }

        // ---------------- compile time ----------------

        /// <summary>Compiles per run: the time of one compile is (run time) / CompileCount.</summary>
        public const int CompileCount = 100;
        const string FibLua = "return function(n) local a, b = 0, 1 for i = 0, n - 1 do local t = a + b a = b b = t end return a end";

        static Action Compile(Action compile)
        {
            compile();
            return () => { for (int i = 0; i < CompileCount; i++) compile(); };
        }

        static Action Compile<T>(Func<T> compile) => Compile(() => { _sinkO = compile(); });
        static object _sinkO;

        public const int LongCount = 25, LongRuns = 10; // 25: YukataScript's lexer stops at 1000 tokens (Lexer.cs: "over")
        static string Long(Func<int, string> f) => string.Concat(System.Linq.Enumerable.Range(0, LongCount).Select(f));
        /// <summary>" + f{k-1}(n)" for k &gt; 0: each function adds the previous one's result, so none is dead code.</summary>
        static string Prev(string name, int k) => k > 0 ? " + " + name + (k - 1) + "(n)" : "";
        static readonly string LongCs = Long(k => $"int F{k}(int n) {{ int a = 0, b = 1; for (int i = 0; i < n; i++) {{ int t = a + b; a = b; b = t; }} return a{Prev("F", k)}; }}\n") + $"F{LongCount - 1}(n)";
        static readonly string LongLua = Long(k => $"local function f{k}(n) local a, b = 0, 1 for i = 0, n - 1 do local t = a + b a = b b = t end return a{Prev("f", k)} end\n") + $"return f{LongCount - 1}";
        static readonly string LongJs = Long(k => $"function f{k}(n) {{ let a = 0, b = 1; for (let i = 0; i < n; i++) {{ const t = (a + b) | 0; a = b; b = t; }} return a{Prev("f", k)}; }}\n");
        // YukataScript: no functions here, so LongCount copies of the loop with their own variables
        static readonly string LongYs = Long(k => $"a{k} := 0\nb{k} := 1\nfor i{k} in ..n {{\n t{k} := a{k} + b{k}\n a{k} = b{k}\n b{k} = t{k}\n}}\n") + "sum = a0";

        static Action CompileLong(Action compile)
        {
            compile();
            return () => { for (int i = 0; i < LongRuns; i++) compile(); };
        }

        static Action CompileLong<T>(Func<T> compile) => CompileLong(() => { _sinkO = compile(); });

        // ---------------- System.Data / SendMessage ----------------

        static Action DataTableCall()
        {
            var t = new System.Data.DataTable();
            var x = t.Columns.Add("x", typeof(float));
            var y = t.Columns.Add("y", typeof(float), "x * x + 1");
            var row = t.Rows.Add(0f);
            row[x] = 3f; Assert.AreEqual(10f, (float)row[y]);
            return () =>
            {
                float s = 0;
                for (int i = 0; i < CallCount; i++) { row[x] = (float)i; s += (float)row[y]; }
                _sinkD = s;
            };
        }

        public sealed class SendTarget : UnityEngine.MonoBehaviour
        {
            public float Result;
            [UnityEngine.Scripting.Preserve] public void G(float x) => Result = x * x + 1;
        }

        static Action SendMessageCall()
        {
            var go = new UnityEngine.GameObject("SendMessageTarget");
            var c = go.AddComponent<SendTarget>();
            go.SendMessage("G", 3f); Assert.AreEqual(10f, c.Result);
            return () =>
            {
                float s = 0;
                for (int i = 0; i < CallCount; i++) { go.SendMessage("G", (float)i); s += c.Result; }
                _sinkD = s;
            };
        }

        // ---------------- Jint ----------------

        static Action JintCall()
        {
            var engine = new Engine();
            engine.Execute("function g(x) { return x * x + 1; }");
            var f = engine.GetValue("g");
            return () =>
            {
                double s = 0;
                for (int i = 0; i < CallCount; i++) s += engine.Invoke(f, i).AsNumber();
                _sinkD = s;
            };
        }

        static Action Jint(int n, string src, double? expected)
        {
            var engine = new Engine();
            engine.Execute(src);
            var f = engine.GetValue("f");
            double Run() => engine.Invoke(f, n).AsNumber();
            if (expected.HasValue) Assert.AreEqual(expected.Value, Run(), 1e-9);
            return () => _sinkD = Run();
        }
    }
}
