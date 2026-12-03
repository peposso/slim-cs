using System.Threading.Tasks;
using System;
using System.Collections.Generic;
using NUnit.Framework;
using Unity.PerformanceTesting;

namespace SlimCs.PerfTests
{
    /// <summary>Stands in for a type that ships later (DLC): no generated wrapper, no AotHint of its own.</summary>
    [UnityEngine.Scripting.Preserve]
    public struct DlcVec
    {
        public float x, y, z;
        public DlcVec(float x, float y, float z) { this.x = x; this.y = y; this.z = z; }
        public static DlcVec zero => default;
        public static DlcVec operator +(DlcVec a, DlcVec b) => new DlcVec(a.x + b.x, a.y + b.y, a.z + b.z);
        public static DlcVec operator *(DlcVec a, float k) => new DlcVec(a.x * k, a.y * k, a.z * k);
        public static float Mix(float a, float b, float t, int sign) => sign * (a + (b - a) * t);
        public static void Accum(ref float acc, float x) => acc += x;
        public static bool TryHalf(int v, out int h) { h = v >> 1; return (v & 1) == 0; }
        public static void Nudge(ref DlcVec v, float d) => v.y += d;
    }

    /// <summary>Host static fields a script reads and writes (SlimBindings.StaticFieldAddress: in place on IL2CPP).</summary>
    [UnityEngine.Scripting.Preserve]
    public static class PerfStatics
    {
        public static DlcVec V = new DlcVec(1, 2, 3);
        public static float K = 0.5f;
        public static int N;
        public static string Name = "";
        public static List<int> Items;
    }

    /// <summary>Same workloads as bench/SlimCs.Benchmarks. Each pair: X.Native (baseline) vs X.SlimCs.</summary>
    public static partial class Workloads
    {
        /// <summary>MiniScriptBench.g.cs (tools/gen_miniscript_bench.py, not committed) adds MiniScript.Native / .SlimCs.</summary>
        static partial void AddMiniScript(Dictionary<string, Func<Action>> map);

        const int N = 1_000_000;
        static int _sinkI;
        static long _sinkL;
        static float _sinkF;

        static List<int> ListData() { var l = new List<int>(); for (int i = 0; i < 100000; i++) l.Add(i & 7); return l; }

        const string StaticScript = "using SlimCs.PerfTests; float s = 0; for (int i = 0; i < 100000; i++) { s += PerfStatics.V.y * PerfStatics.K; PerfStatics.N++; } s";

        static float StaticNative() { float s = 0; for (int i = 0; i < 100000; i++) { s += PerfStatics.V.y * PerfStatics.K; PerfStatics.N++; } return s; }

        /// <summary>inPlace false: compiled with SlimBindings.StaticFieldAddress off (reflection / wrappers).</summary>
        static Action StaticField(bool inPlace)
        {
            var old = SlimBindings.StaticFieldAddress;
            if (!inPlace) SlimBindings.StaticFieldAddress = null;
            try
            {
                var f = SlimScript.Compile<float>(StaticScript);
                int n0 = PerfStatics.N;
                Assert.AreEqual(StaticNative(), f());
                Assert.AreEqual(n0 + 200000, PerfStatics.N);
                // reference stores (write barrier through `ref object`), then a collection: the stored objects stay alive
                var refs = SlimScript.Compile<string>("using SlimCs.PerfTests; using System.Collections.Generic; PerfStatics.Name = \"\"; for (int i = 0; i < 1000; i++) { PerfStatics.Name = \"n\" + i; PerfStatics.Items = new List<int> { i, i + 1 }; } PerfStatics.Name");
                Assert.AreEqual("n999", refs());
                GC.Collect(); GC.Collect();
                Assert.AreEqual("n999", PerfStatics.Name);
                Assert.AreEqual(1000, PerfStatics.Items[1]);
                var addr = old?.Invoke(typeof(PerfStatics).GetField(nameof(PerfStatics.V))!) ?? IntPtr.Zero;
                UnityEngine.Debug.Log($"[STATIC] inPlace={inPlace} address found={addr != IntPtr.Zero}");
                return () => _sinkF = f();
            }
            finally { SlimBindings.StaticFieldAddress = old; }
        }

        static Action ListFor()
        {
            var l = ListData();
            var f = SlimScript.Compile<List<int>, long>("l", "long s = 0; for (int i = 0; i < l.Count; i++) s += l[i]; s");
            long expect = 0; for (int i = 0; i < l.Count; i++) expect += l[i];
            Assert.AreEqual(expect, f(l));
            return () => _sinkL = f(l);
        }

        /// <summary>Compiles with IL2CPP method pointers on (the bench itself runs after).</summary>
        static Action Ptr(Func<Action> make)
        {
            bool old = SlimBindings.UseIl2CppMethodPointers;
            SlimBindings.UseIl2CppMethodPointers = true;
            try { return make(); }
            finally { SlimBindings.UseIl2CppMethodPointers = old; }
        }

        static (Dictionary<long, int>, List<short>) ForeachData()
        {
            var d = new Dictionary<long, int>(); var l = new List<short>();
            for (int i = 0; i < 100000; i++) { d[i] = i & 7; l.Add((short)(i & 3)); }
            return (d, l);
        }

        static Action ForeachScript(bool structEnum, bool ptr)
        {
            var (d, l) = ForeachData();
            SlimBindings.UseStructEnumerators = structEnum;
            bool oldPtr = SlimBindings.UseIl2CppMethodPointers;
            SlimBindings.UseIl2CppMethodPointers = ptr;
            var f = SlimScript.Compile<Dictionary<long, int>, List<short>, long>("d", "l", "long s = 0; foreach (var kv in d) s += kv.Value; foreach (var x in l) s += x; s");
            SlimBindings.UseStructEnumerators = true;
            SlimBindings.UseIl2CppMethodPointers = oldPtr;
            UnityEngine.Debug.Log($"[ENUM] struct={structEnum} ptr={ptr}: {SlimBindings.LastEnumAdapter}");
            long expect = 0; foreach (var kv in d) expect += kv.Value; foreach (var x in l) expect += x;
            Assert.AreEqual(expect, f(d, l));
            return () => _sinkL = f(d, l);
        }
        static double _sinkD;

        const int CtorN = 100_000;
        const string CtorSrc = "using UnityEngine; var p = Vector3.zero; for (int i = 0; i < n; i++) { p = p + new Vector3(i, 0, 1); } p";

        static UnityEngine.Vector3 NativeCtor(int n)
        {
            var p = UnityEngine.Vector3.zero;
            for (int i = 0; i < n; i++) { p = p + new UnityEngine.Vector3(i, 0, 1); }
            return p;
        }

        static Action Vec(string src, int n, UnityEngine.Vector3 expected)
        {
            var f = SlimScript.Compile<UnityEngine.Vector3, int, UnityEngine.Vector3>("v", "n", src);
            Assert.AreEqual(expected, f(UnityEngine.Vector3.one, n));
            return () => _sinkV = f(UnityEngine.Vector3.one, n);
        }

        static Action WithPtr(string src, int n)
        {
#if ENABLE_IL2CPP && !UNITY_EDITOR
            SlimBindings.UseGeneratedWrappers = false;
            SlimBindings.UseIl2CppMethodPointers = true;
            try
            {
                return Vec(src, n, src == CtorSrc ? NativeCtor(n) : NativeVec(UnityEngine.Vector3.one, n));
            }
            finally { SlimBindings.UseGeneratedWrappers = true; SlimBindings.UseIl2CppMethodPointers = false; }
#else
            Assert.Ignore("IL2CPP only");
            return null;
#endif
        }

        const string DlcSrc = "using SlimCs.PerfTests; var p = DlcVec.zero; var d = new DlcVec(1, 1, 1); for (int i = 0; i < n; i++) { p = p + d * 0.5f; d.y -= 0.01f; } p.x + p.y + p.z";

        static float NativeDlc(int n)
        {
            var p = DlcVec.zero; var d = new DlcVec(1, 1, 1);
            for (int i = 0; i < n; i++) { p = p + d * 0.5f; d.y -= 0.01f; }
            return p.x + p.y + p.z;
        }

        static Action WithDlc(bool share)
        {
#if ENABLE_IL2CPP && !UNITY_EDITOR
            SlimBindings.UseIl2CppMethodPointers = true;
            SlimBindings.ShareInvokerShapes = share;
            try
            {
                var f = SlimScript.Compile<int, float>("n", DlcSrc);
                Assert.AreEqual(NativeDlc(VecN), f(VecN));
                return () => _sinkD = f(VecN);
            }
            finally { SlimBindings.UseIl2CppMethodPointers = false; SlimBindings.ShareInvokerShapes = true; }
#else
            Assert.Ignore("IL2CPP only");
            return null;
#endif
        }

        const string RefSrc = "using SlimCs.PerfTests; float s = 0; int c = 0; var v = DlcVec.zero; var a = new float[4]; for (int i = 0; i < n; i++) { DlcVec.Accum(ref s, 0.5f); if (DlcVec.TryHalf(i, out var h)) c += h; DlcVec.Nudge(ref v, 1); DlcVec.Accum(ref a[i & 3], 1); } s + c + v.y + a[1]";

        static float NativeRef(int n)
        {
            float s = 0; int c = 0; var v = DlcVec.zero; var a = new float[4];
            for (int i = 0; i < n; i++) { DlcVec.Accum(ref s, 0.5f); if (DlcVec.TryHalf(i, out var h)) c += h; DlcVec.Nudge(ref v, 1); DlcVec.Accum(ref a[i & 3], 1); }
            return s + c + v.y + a[1];
        }

        static Action WithPtrF(string src, float expected)
        {
#if ENABLE_IL2CPP && !UNITY_EDITOR
            SlimBindings.UseIl2CppMethodPointers = true;
            try
            {
                var f = SlimScript.Compile<int, float>("n", src);
                Assert.AreEqual(expected, f(VecN));
                return () => _sinkD = f(VecN);
            }
            finally { SlimBindings.UseIl2CppMethodPointers = false; }
#else
            Assert.Ignore("IL2CPP only");
            return null;
#endif
        }

        const string Dlc4Src = "using SlimCs.PerfTests; float s = 0; for (int i = 0; i < n; i++) { s += DlcVec.Mix(1, 2, 0.5f, 1); } s";

        static float NativeDlc4(int n)
        {
            float s = 0;
            for (int i = 0; i < n; i++) { s += DlcVec.Mix(1, 2, 0.5f, 1); }
            return s;
        }

        static Action WithDlc4()
        {
#if ENABLE_IL2CPP && !UNITY_EDITOR
            SlimBindings.UseIl2CppMethodPointers = true;
            try
            {
                var f = SlimScript.Compile<int, float>("n", Dlc4Src);
                Assert.AreEqual(NativeDlc4(VecN), f(VecN));
                return () => _sinkD = f(VecN);
            }
            finally { SlimBindings.UseIl2CppMethodPointers = false; }
#else
            Assert.Ignore("IL2CPP only");
            return null;
#endif
        }

        const int VecN = 100_000;
        const string VecSrc = "using UnityEngine; var p = Vector3.zero; var d = v; for (int i = 0; i < n; i++) { p = p + d * 0.5f; d.y -= 0.01f; } p";
        static UnityEngine.Vector3 _sinkV;

        static UnityEngine.Vector3 NativeVec(UnityEngine.Vector3 v, int n)
        {
            var p = UnityEngine.Vector3.zero; var d = v;
            for (int i = 0; i < n; i++) { p = p + d * 0.5f; d.y -= 0.01f; }
            return p;
        }

        const string LoopSrc = "int sum = 0; for (int i = 0; i < n; i++) sum += i & 7; sum";
        const string FibSrc = "int a = 0, b = 1; for (int i = 0; i < n; i++) { int t = a + b; a = b; b = t; } a";
        const string FloatSrc = "double s = 0; for (int i = 1; i <= n; i++) { double x = i; s += 1.0 / (x * x); } s";

        public static IEnumerable<string> Names => Map.Keys;

        const int SpanArgN = 2000;
        const string SpanArgSrc = @"using System;
long s = 0;
ReadOnlySpan<char> all = ""12,345,6789,42,7,100000,3"";
var buf = new byte[8];
for (int k = 0; k < n; k++)
{
    int start = 0;
    for (int i = 0; i <= all.Length; i++)
        if (i == all.Length || all[i] == ',') { s += int.Parse(all.Slice(start, i - start)); start = i + 1; }
    BitConverter.TryWriteBytes(buf.AsSpan(2, 4), k);
    s += System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(buf.AsSpan(2));
}
return s;";
        static long SpanArgNative(int n)
        {
            long s = 0;
            ReadOnlySpan<char> all = "12,345,6789,42,7,100000,3";
            var buf = new byte[8];
            for (int k = 0; k < n; k++)
            {
                int start = 0;
                for (int i = 0; i <= all.Length; i++)
                    if (i == all.Length || all[i] == ',') { s += int.Parse(all.Slice(start, i - start)); start = i + 1; }
                BitConverter.TryWriteBytes(buf.AsSpan(2, 4), k);
                s += System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(buf.AsSpan(2));
            }
            return s;
        }

        static Workloads()
        {
            SlimBindings.MissingAotHint = h => UnityEngine.Debug.LogWarning("[SlimCs] missing AotHint: " + h);
            UnityEngine.Debug.Log("[SlimCs] IL2CPP method pointers: " + SlimBindings.UseIl2CppMethodPointers);
            foreach (var kv in Engines.All(N, NativeLoop(N), NativeFloat(N))) Map.Add(kv.Key, kv.Value);
            AddMiniScript(Map);
            // LINQ on int[1000] (Algorithms.cs LinqOps): the operators as called now vs the same written as loops
            foreach (var (name, src, native) in SlimCs.Workloads.LinqOps.All)
            {
                var nat = native;
                Map.Add("L" + name + ".Native", () => () => _sinkL = nat(200));
                Map.Add("L" + name + ".SlimCs", () =>
                {
                    var f = SlimScript.Compile<int, long>("n", src);
                    Assert.AreEqual(nat(200), f(200));
                    return () => _sinkL = f(200);
                });
            }
        }

        static bool _nullChecked;
        /// <summary>Method-pointer call on a null receiver: NullReferenceException, not a crash (RecvPtr / ChkPtr).</summary>
        static void CheckNullReceiver()
        {
            if (_nullChecked) return; _nullChecked = true;
            bool old = SlimBindings.UseIl2CppMethodPointers;
            SlimBindings.UseIl2CppMethodPointers = true;
            try
            {
                var f = SlimScript.Compile<string, int>("t", "t.Trim().Length");
                var g = SlimScript.Compile<int, int>("n", "var sb = new System.Text.StringBuilder(); sb.Append(n).Append(',').Append(n + 1); sb.ToString().Length");
                string r;
                try { f(null); r = "no exception"; } catch (System.NullReferenceException) { r = "NullReferenceException"; } catch (System.Exception e) { r = e.GetType().Name; }
                UnityEngine.Debug.Log($"[CHECK] null receiver: {r}; chained Append: {g(12)} (expect 5)");
            }
            finally { SlimBindings.UseIl2CppMethodPointers = old; }
        }

        static bool _offLogged;
        static void LogOffsets()
        {
            if (_offLogged) return; _offLogged = true;
            const System.Reflection.BindingFlags all = System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Static;
            var sb = typeof(SlimBindings);
            var uo = sb.GetMethod("UnityFieldOffset", all); var ps = sb.GetMethod("ProbeOffset", all); var pc = sb.GetMethod("ProbeClassField", all);
            void One(System.Type t, string name)
            {
                var f = t.GetField(name, all); if (f == null) { UnityEngine.Debug.Log($"[OFFSET] {t.Name}.{name} missing"); return; }
                object probe = t.IsValueType ? ps.Invoke(null, new object[] { t, f }) : pc.Invoke(null, new object[] { t, f });
                UnityEngine.Debug.Log($"[OFFSET] {t.Name}.{name} unity={uo.Invoke(null, new object[] { f })} probe={probe}");
            }
            One(typeof(UnityEngine.Vector3), "y"); One(typeof(UnityEngine.Vector3), "z"); One(typeof(UnityEngine.Bounds), "m_Extents");
            One(typeof(System.Collections.Generic.List<int>), "_size"); One(typeof(System.Collections.Generic.List<int>), "_version");
            One(typeof(System.Collections.Generic.Dictionary<int, int>), "_count"); One(typeof(SlimCs.ScriptObject), "V0");
        }

        // rows compile without method pointers unless they ask (Ptr / WithPtr...): comparable with earlier results
        public static Action Get(string name)
        {
            UnityEngine.Debug.Log("[SlimCs] IsIl2Cpp=" + SlimBindings.IsIl2Cpp);
            LogOffsets();
            CheckNullReceiver();
            bool def = SlimBindings.UseIl2CppMethodPointers;
            SlimBindings.UseIl2CppMethodPointers = false;
            try { return Map[name](); }
            finally { SlimBindings.UseIl2CppMethodPointers = def; }
        }

        static readonly Dictionary<string, Func<Action>> Map = new Dictionary<string, Func<Action>>
        {
            ["Loop.Native"] = () => () => _sinkI = NativeLoop(N),
            ["Loop.SlimCs"] = () =>
            {
                var f = SlimScript.Compile<int, int>("n", LoopSrc);
                Assert.AreEqual(NativeLoop(N), f(N));
                return () => _sinkI = f(N);
            },
            ["Fib.Native"] = () => () => _sinkI = NativeFib(N),
            ["Fib.SlimCs"] = () =>
            {
                var f = SlimScript.Compile<int, int>("n", FibSrc);
                Assert.AreEqual(NativeFib(N), f(N));
                return () => _sinkI = f(N);
            },
            ["Float.Native"] = () => () => _sinkD = NativeFloat(N),
            ["Float.SlimCs"] = () =>
            {
                var f = SlimScript.Compile<int, double>("n", FloatSrc);
                Assert.AreEqual(NativeFloat(N), f(N), 1e-9);
                return () => _sinkD = f(N);
            },
            ["Vector3.Native"] = () => () => _sinkV = NativeVec(UnityEngine.Vector3.one, VecN),
            // reflection + CreateDelegate strategy (no generated code): MakeGenericType'd invokers, fully-shared generics on IL2CPP
            ["Vector3.SlimCsDelegate"] = () =>
            {
                SlimBindings.UseGeneratedWrappers = false;
                Func<UnityEngine.Vector3, int, UnityEngine.Vector3> f;
                try { f = SlimScript.Compile<UnityEngine.Vector3, int, UnityEngine.Vector3>("v", "n", VecSrc); }
                finally { SlimBindings.UseGeneratedWrappers = true; }
                Assert.AreEqual(NativeVec(UnityEngine.Vector3.one, VecN), f(UnityEngine.Vector3.one, VecN));
                return () => _sinkV = f(UnityEngine.Vector3.one, VecN);
            },
            // IL2CPP: native MethodInfo::methodPointer called directly (no generated code, handles ctors)
            ["Vector3.SlimCsPtr"] = () => WithPtr(VecSrc, VecN),
            ["Dlc.Native"] = () => () => _sinkD = NativeDlc(VecN),
            ["Dlc.SlimCsPtr"] = () => WithDlc(true),
            ["Dlc.SlimCsPtrNoShare"] = () => WithDlc(false),
            ["Lambda.Native"] = () => { var l = Ints(N); return () => { int s = 0; l.ForEach(x => s += x & 7); _sinkI = s; }; },
            ["Lambda.SlimCs"] = () =>
            {
                var l = Ints(N);
                var f = SlimScript.Compile<List<int>, int>("l", "int s = 0; l.ForEach(x => s += x & 7); s");
                Assert.AreEqual(NativeLoop(N), f(l));
                return () => _sinkI = f(l);
            },
            // escaping closures: one made per call (Env + Lam + delegate), called while current and after the next is made
            ["Closure.Native"] = () => () =>
            {
                Func<int> Make(int k) { int c = k; return () => c++; }
                int s = 0; Func<int> prev = Make(0);
                for (int i = 0; i < 100_000; i++) { var f = Make(i); f(); s += f() + (prev() & 1); prev = f; }
                _sinkI = s;
            },
            ["Closure.SlimCs"] = () =>
            {
                var g = SlimScript.Compile<int, int>("n", "Func<int> Make(int k) { int c = k; return () => c++; } int s = 0; Func<int> prev = Make(0); for (int i = 0; i < n; i++) { var f = Make(i); f(); s += f() + (prev() & 1); prev = f; } s");
                Func<int> Make(int k) { int c = k; return () => c++; }
                int e = 0; Func<int> pv = Make(0);
                for (int i = 0; i < 100_000; i++) { var f = Make(i); f(); e += f() + (pv() & 1); pv = f; }
                Assert.AreEqual(e, g(100_000));
                return () => _sinkI = g(100_000);
            },
            // iterators (yield): MoveNext copies the function's region in and out around each step
            ["Iter.Native"] = () => () =>
            {
                IEnumerable<int> Range(int n) { for (int i = 0; i < n; i++) yield return i & 7; }
                int s = 0; foreach (var x in Range(100_000)) s += x; _sinkI = s;
            },
            ["Iter.SlimCs"] = () =>
            {
                var g = SlimScript.Compile<int, int>("n", "IEnumerable<int> Range(int n) { for (int i = 0; i < n; i++) yield return i & 7; } int s = 0; foreach (var x in Range(n)) s += x; s");
                Assert.AreEqual(NativeLoop(100_000), g(100_000));
                return () => _sinkI = g(100_000);
            },
            // async functions whose awaits are already completed (the state and Task per call, struct awaiters)
            ["Async.Native"] = () => () =>
            {
                async Task<int> F(int i) => await Task.FromResult(i & 7);
                int s = 0; for (int i = 0; i < 10_000; i++) s += F(i).Result; _sinkI = s;
            },
            ["Async.SlimCs"] = () =>
            {
                var g = SlimScript.Compile<int, int>("n", "async Task<int> F(int i) => await Task.FromResult(i & 7); int s = 0; for (int i = 0; i < n; i++) s += F(i).Result; s");
                Assert.AreEqual(NativeLoop(10_000), g(10_000));
                return () => _sinkI = g(10_000);
            },
            // async functions returning types with an AsyncMethodBuilder (completed at once): ValueTask<T>, Unity's Awaitable<T>
            ["AsyncB.Native"] = () => () =>
            {
                async ValueTask<int> V(int i) => await Task.FromResult(i & 3);
                async UnityEngine.Awaitable<int> A(int i) { await Task.CompletedTask; return i & 4; }
                int s = 0; for (int i = 0; i < 1000; i++) s += V(i).Result + A(i).GetAwaiter().GetResult(); _sinkI = s;
            },
            ["AsyncB.SlimCs"] = () =>
            {
                var g = SlimScript.Compile<int, int>("n", "async ValueTask<int> V(int i) => await Task.FromResult(i & 3); async UnityEngine.Awaitable<int> A(int i) { await Task.CompletedTask; return i & 4; } int s = 0; for (int i = 0; i < n; i++) s += V(i).Result + A(i).GetAwaiter().GetResult(); s");
                int e = 0; for (int i = 0; i < 1000; i++) e += (i & 3) + (i & 4);
                Assert.AreEqual(e, g(1000));
                return () => _sinkI = g(1000);
            },
            ["Generic.Native"] = () => () => { var l = new List<int>(); Func<int, int> f = x => x & 7; for (int i = 0; i < 100_000; i++) l.Add(f(i)); int s = 0; for (int i = 0; i < l.Count; i++) s += l[i]; _sinkI = s; },
            ["Generic.SlimCs"] = () =>
            {
                var g = SlimScript.Compile<int, int>("n", "using System.Collections.Generic; var l = new List<int>(); Func<int, int> f = x => x & 7; for (int i = 0; i < n; i++) l.Add(f(i)); int s = 0; for (int i = 0; i < l.Count; i++) s += l[i]; s");
                Assert.AreEqual(NativeLoop(100_000), g(100_000));
                return () => _sinkI = g(100_000);
            },
            ["GenMethod.Native"] = () =>
            {
                var go = new UnityEngine.GameObject("g"); var arr = new[] { 1, 2, 3, 4 };
                return () => { int s = 0; for (int i = 0; i < 100_000; i++) { var t = go.GetComponent<UnityEngine.Transform>(); s += t.childCount + System.Array.IndexOf(arr, i & 3); } _sinkI = s; };
            },
            ["GenMethod.SlimCsPtr"] = () =>
            {
#if ENABLE_IL2CPP && !UNITY_EDITOR
                SlimBindings.UseIl2CppMethodPointers = true;
                try
                {
                    var go = new UnityEngine.GameObject("g"); var arr = new[] { 1, 2, 3, 4 };
                    var f = SlimScript.Compile<UnityEngine.GameObject, int[], int>("go", "arr", "int s = 0; for (int i = 0; i < 100000; i++) { var t = go.GetComponent<Transform>(); s += t.childCount + Array.IndexOf(arr, i & 3); } s");
                    int expect = 0; for (int i = 0; i < 100_000; i++) expect += System.Array.IndexOf(arr, i & 3);
                    Assert.AreEqual(expect, f(go, arr));
                    return () => _sinkI = f(go, arr);
                }
                finally { SlimBindings.UseIl2CppMethodPointers = false; }
#else
                Assert.Ignore("IL2CPP only");
                return null;
#endif
            },
            ["Linq.Native"] = () => { var l = Ints(1000); return () => { int s = 0; for (int k = 0; k < 100; k++) s += System.Linq.Enumerable.Sum(System.Linq.Enumerable.Select(System.Linq.Enumerable.Where(l, x => (x & 1) == 0), x => x & 7)); _sinkI = s; }; },
            ["Linq.SlimCs"] = () =>
            {
                var l = Ints(1000);
                var sw = System.Diagnostics.Stopwatch.StartNew();
                var f = SlimScript.Compile<List<int>, int>("l", "using System.Linq; int s = 0; for (int k = 0; k < 100; k++) s += l.Where(x => (x & 1) == 0).Select(x => x & 7).Sum(); s");
                UnityEngine.Debug.Log($"[SlimCs] first extension-method compile: {sw.Elapsed.TotalMilliseconds:F1} ms");
                sw.Restart();
                SlimScript.Compile<List<int>, int>("l", "using System.Linq; l.Where(x => x > 1).Count()");
                UnityEngine.Debug.Log($"[SlimCs] second compile: {sw.Elapsed.TotalMilliseconds:F1} ms");
                int expect = 0; for (int k = 0; k < 100; k++) foreach (var x in l) if ((x & 1) == 0) expect += x & 7;
                Assert.AreEqual(expect, f(l));
                return () => _sinkI = f(l);
            },
            ["Enum.Native"] = () => { var l = Ints(1000); return () => { int s = 0; for (int k = 0; k < 100; k++) foreach (var x in System.Linq.Enumerable.Where(l, v => (v & 1) == 0)) s += x & 7; _sinkI = s; }; },
            ["Enum.SlimCs"] = () =>
            {
                var l = Ints(1000);
                var f = SlimScript.Compile<List<int>, int>("l", "using System.Linq; int s = 0; for (int k = 0; k < 100; k++) foreach (var x in l.Where(v => (v & 1) == 0)) s += x & 7; s");
                int expect = 0; for (int k = 0; k < 100; k++) foreach (var x in l) if ((x & 1) == 0) expect += x & 7;
                Assert.AreEqual(expect, f(l));
                return () => _sinkI = f(l);
            },
            ["TryLoop.Native"] = () => () => { int sum = 0; try { for (int i = 0; i < N; i++) sum += i & 7; } catch (System.Exception) { sum = -1; } _sinkI = sum; },
            ["TryLoop.SlimCs"] = () =>
            {
                var f = SlimScript.Compile<int, int>("n", "int sum = 0; try { for (int i = 0; i < n; i++) sum += i & 7; } catch (Exception) { sum = -1; } sum");
                Assert.AreEqual(NativeLoop(N), f(N));
                var g = SlimScript.Compile<int, int>("n", "int r = 0; for (int i = 0; i < n; i++) { try { var a = new int[1]; a[i & 1] = 1; r += 1; } catch (IndexOutOfRangeException) { r += 100; } finally { r += 10000; } } r");
                Assert.AreEqual(2 * 1 + 2 * 100 + 4 * 10000, g(4));
                return () => _sinkI = f(N);
            },
            ["Ref.Native"] = () => () => _sinkD = NativeRef(VecN),
            ["Ref.SlimCsPtr"] = () => WithPtrF(RefSrc, NativeRef(VecN)),
            ["Dlc4.Native"] = () => () => _sinkD = NativeDlc4(VecN),
            ["Dlc4.SlimCsPtr"] = () => WithDlc4(),
            ["Ctor.Native"] = () => () => _sinkV = NativeCtor(CtorN),
            ["Ctor.SlimCs"] = () => Vec(CtorSrc, CtorN, NativeCtor(CtorN)),
            ["Ctor.SlimCsPtr"] = () => WithPtr(CtorSrc, CtorN),
            ["Vector3.SlimCs"] = () =>
            {
                var f = SlimScript.Compile<UnityEngine.Vector3, int, UnityEngine.Vector3>("v", "n", VecSrc);
                Assert.AreEqual(NativeVec(UnityEngine.Vector3.one, VecN), f(UnityEngine.Vector3.one, VecN));
                return () => _sinkV = f(UnityEngine.Vector3.one, VecN);
            },
            // host methods taking spans (int.Parse(ReadOnlySpan<char>), BitConverter.TryWriteBytes(Span<byte>, int),
            // BinaryPrimitives.ReadInt32LittleEndian): IL2CPP passes the script's spans as their 16 bytes (SpanArgs);
            // the write into buf.AsSpan(2, 4) must reach buf
            ["SpanArg.Native"] = () => () => _sinkL = SpanArgNative(SpanArgN),
            ["SpanArg.SlimCs"] = () => Ptr(() =>
            {
                UnityEngine.Debug.Log($"[SlimCs] SpanArgs: span fields {typeof(Span<byte>).GetFields(System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic).Length}, usable {typeof(SlimScript).Assembly.GetType("SlimCs.SpanArgs")?.GetProperty("Usable")?.GetValue(null)} {typeof(SlimScript).Assembly.GetType("SlimCs.SpanArgs")?.GetField("Why")?.GetValue(null)}");
                var f = SlimScript.Compile<int, long>("n", SpanArgSrc);
                Assert.AreEqual(SpanArgNative(SpanArgN), f(SpanArgN));
                return () => _sinkL = f(SpanArgN);
            }),
            // miniray: a C ray marcher (MiniRay.cs), every 10th pixel of 600x220. Calls, Vector3, MathF, recursion
            ["MiniRay.Native"] = () => () => _sinkL = SlimCs.Workloads.MiniRay.Native(10),
            ["MiniRay.SlimCs"] = () =>
            {
                var sw = System.Diagnostics.Stopwatch.StartNew();
                var f = SlimScript.Compile<int, long>("step", SlimCs.Workloads.MiniRay.Script);
                UnityEngine.Debug.Log($"[SlimCs] MiniRay compile: {sw.Elapsed.TotalMilliseconds:F1} ms");
                Assert.AreEqual(SlimCs.Workloads.MiniRay.Native(10), f(10));
                return () => _sinkL = f(10);
            },
            // the same miniray as WebAssembly (MiniRayWasm.cs) in WACS, a pure C# wasm interpreter: default and fastest mode
            ["MiniRay.WACS"] = () => Wacs(SlimCs.Workloads.MiniRayWasm.Mode.Plain),
            ["MiniRay.WACSSwitch"] = () => Wacs(SlimCs.Workloads.MiniRayWasm.Mode.SwitchSuper),
            // WACS transpiler (tools/wasm: wacs build --emission aot-linked): the wasm as a .NET assembly, compiled by IL2CPP.
            // Its runtime is tools/wasm/WacsTranspilerRuntime (the part of Wacs.Transpiler.Lib it calls, built for netstandard2.1)
            ["MiniRay.WACSAot"] = () =>
            {
                var m = new MiniRayAot.MiniRayLinked.Module();
                Assert.AreEqual(SlimCs.Workloads.MiniRay.Native(10), m.run(10));
                return () => _sinkL = m.run(10);
            },
            // Workloads.cs: fannkuch-redux, n-body, binary-trees, A* (native C# vs the same program as a script)
            ["Fannkuch.Native"] = () => () => _sinkL = SlimCs.Workloads.Fannkuch.Native(9),
            ["Fannkuch.SlimCs"] = () =>
            {
                var f = SlimScript.Compile<int, long>("n", SlimCs.Workloads.Fannkuch.Script);
                Assert.AreEqual(SlimCs.Workloads.Fannkuch.Native(9), f(9));
                return () => _sinkL = f(9);
            },
            ["NBody.Native"] = () => () => _sinkD = SlimCs.Workloads.NBody.Native(200000),
            ["NBody.SlimCs"] = () =>
            {
                var f = SlimScript.Compile<int, double>("n", SlimCs.Workloads.NBody.Script);
                Assert.AreEqual(SlimCs.Workloads.NBody.Native(200000), f(200000));
                return () => _sinkD = f(200000);
            },
            ["Virtual.Native"] = () => () => _sinkL = SlimCs.Workloads.VirtualCalls.Native(200),
            ["Virtual.SlimCs"] = () =>
            {
                var f = SlimScript.Compile<int, long>("n", SlimCs.Workloads.VirtualCalls.Script);
                Assert.AreEqual(SlimCs.Workloads.VirtualCalls.Native(200), f(200));
                return () => _sinkL = f(200);
            },
            ["BinTrees.Native"] = () => () => _sinkL = SlimCs.Workloads.BinaryTrees.Native(12),
            ["BinTrees.SlimCs"] = () =>
            {
                var f = SlimScript.Compile<int, long>("n", SlimCs.Workloads.BinaryTrees.Script);
                Assert.AreEqual(SlimCs.Workloads.BinaryTrees.Native(12), f(12));
                return () => _sinkL = f(12);
            },
            // the node class from the host (exported) instead of the script's own class
            ["BinTreesHost.Native"] = () => () => _sinkL = SlimCs.Workloads.BinaryTrees.Native(12),
            ["BinTreesHost.SlimCs"] = () =>
            {
                var f = SlimScript.Compile<int, long>("n", SlimCs.Workloads.BinaryTrees.ScriptHost);
                Assert.AreEqual(SlimCs.Workloads.BinaryTrees.Native(12), f(12));
                return () => _sinkL = f(12);
            },
            ["AStar.Native"] = () => () => _sinkL = SlimCs.Workloads.AStar.Native(40),
            ["AStar.SlimCs"] = () =>
            {
                var f = SlimScript.Compile<int, long>("n", SlimCs.Workloads.AStar.Script);
                Assert.AreEqual(SlimCs.Workloads.AStar.Native(40), f(40));
                return () => _sinkL = f(40);
            },
            // Algorithms.cs: everyday algorithms (quicksort, CRC-32, FNV-1a, sieve, Dictionary counting)
            // MiniJsonBench.g.cs: the unmodified MiniJSON source parsing + serializing 2000 records
            ["MiniJson.Native"] = () => () => _sinkL = SlimCs.Workloads.MiniJsonBench.Native(2000),
            ["MiniJson.SlimCs"] = () =>
            {
                var f = SlimScript.Compile<int, long>("n", SlimCs.Workloads.MiniJsonBench.Script);
                Assert.AreEqual(SlimCs.Workloads.MiniJsonBench.Native(2000), f(2000));
                return () => _sinkL = f(2000);
            },
            ["MiniJson.SlimCsPtr"] = () => Ptr(() =>
            {
                var f = SlimScript.Compile<int, long>("n", SlimCs.Workloads.MiniJsonBench.Script);
                Assert.AreEqual(SlimCs.Workloads.MiniJsonBench.Native(2000), f(2000));
                return () => _sinkL = f(2000);
            }),
            // spans: a 16-byte window summed by a script function, 100k times (span: no copy; copy: a[x..y] allocates)
            ["Span.Native"] = () => () => _sinkL = VmPerfTests.SpanNative(100000),
            ["Span.SlimCs"] = () =>
            {
                var f = SlimScript.Compile<int, long>("n", VmPerfTests.SpanCommon + "for (int k = 0; k < n; k++) r += Sum(a.AsSpan(k & 1023, 16));\nreturn r;");
                Assert.AreEqual(VmPerfTests.SpanNative(100000), f(100000));
                return () => _sinkL = f(100000);
            },
            ["SpanCopy.SlimCs"] = () =>
            {
                var f = SlimScript.Compile<int, long>("n", VmPerfTests.SpanCommon + "for (int k = 0; k < n; k++) r += Sum(a[(k & 1023)..((k & 1023) + 16)]);\nreturn r;");
                Assert.AreEqual(VmPerfTests.SpanNative(100000), f(100000));
                return () => _sinkL = f(100000);
            },
            // value structs in host generics: a 6-byte struct (a long) and a 12-byte one (Bits128) in List<T>, arrays and object
            ["ValueList.SlimCs"] = () =>
            {
                const string src = @"
struct P { public int X; public short Y; public P(int x, short y) { X = x; Y = y; } }
struct Q { public int A, B, C; }
var l = new System.Collections.Generic.List<P>();
var lq = new System.Collections.Generic.List<Q>();
for (int i = 0; i < n; i++) { l.Add(new P(i, (short)(i & 7))); var q = new Q(); q.A = i; q.C = 2; lq.Add(q); }
var arr = l.ToArray();
object o = arr[n / 2];
long s = ((P)o).X;
foreach (var p in l) s += p.X * 3 + p.Y;
for (int i = 0; i < lq.Count; i++) s += lq[i].A + lq[i].C;
return s + arr.Length;";
                var f = SlimScript.Compile<int, long>("n", src);
                long expect = 0; { int n = 1000; expect = n / 2; for (int i = 0; i < n; i++) expect += i * 3 + (i & 7) + i + 2; expect += n; }
                Assert.AreEqual(expect, f(1000));
                return () => _sinkL = f(1000);
            },
            // PngBench.g.cs: BigGustave (unmodified decoder) decoding a 128x128 RGBA PNG built with all five row filters
            ["Png.Native"] = () => () => _sinkL = SlimCs.Workloads.PngBench.Native(128),
            ["Png.SlimCs"] = () =>
            {
                var f = SlimScript.Compile<int, long>("n", SlimCs.Workloads.PngBench.Script);
                Assert.AreEqual(SlimCs.Workloads.PngBench.Native(128), f(128));
                return () => _sinkL = f(128);
            },
            // StbBench.g.cs: SafeStbImageSharp (unmodified) decoding a 128x128 JPEG and PNG
            ["Stb.Native"] = () => () => _sinkL = SlimCs.Workloads.StbBench.Native(1),
            ["Stb.SlimCs"] = () =>
            {
                var f = SlimScript.Compile<int, long>("n", SlimCs.Workloads.StbBench.Script);
                Assert.AreEqual(SlimCs.Workloads.StbBench.Native(1), f(1));
                return () => _sinkL = f(1);
            },
            // compile time of the Stb script (stb_image port, 5.4k lines: lexing, two binding passes, inlining)
            ["StbCompile.SlimCs"] = () => () => _sinkL = SlimScript.Compile<int, long>("n", SlimCs.Workloads.StbBench.Script).GetHashCode(),
            // QoiBench.g.cs: QoiSharp (unmodified) encoding then decoding a 256x256 RGBA image
            ["Qoi.Native"] = () => () => _sinkL = SlimCs.Workloads.QoiBench.Native(256),
            ["Qoi.SlimCs"] = () =>
            {
                var f = SlimScript.Compile<int, long>("n", SlimCs.Workloads.QoiBench.Script);
                Assert.AreEqual(SlimCs.Workloads.QoiBench.Native(256), f(256));
                return () => _sinkL = f(256);
            },
            ["QSort.Native"] = () => () => _sinkL = SlimCs.Workloads.QuickSort.Native(200000),
            ["QSort.SlimCs"] = () =>
            {
                var f = SlimScript.Compile<int, long>("n", SlimCs.Workloads.QuickSort.Script);
                Assert.AreEqual(SlimCs.Workloads.QuickSort.Native(200000), f(200000));
                return () => _sinkL = f(200000);
            },
            ["Crc32.Native"] = () => () => _sinkL = SlimCs.Workloads.Crc32.Native(1000000),
            ["Crc32.SlimCs"] = () =>
            {
                var f = SlimScript.Compile<int, long>("n", SlimCs.Workloads.Crc32.Script);
                Assert.AreEqual(SlimCs.Workloads.Crc32.Native(1000000), f(1000000));
                return () => _sinkL = f(1000000);
            },
            ["Fnv.Native"] = () => () => _sinkL = SlimCs.Workloads.Fnv.Native(100000),
            ["Fnv.SlimCs"] = () =>
            {
                var f = SlimScript.Compile<int, long>("n", SlimCs.Workloads.Fnv.Script);
                Assert.AreEqual(SlimCs.Workloads.Fnv.Native(100000), f(100000));
                return () => _sinkL = f(100000);
            },
            ["Sieve.Native"] = () => () => _sinkL = SlimCs.Workloads.Sieve.Native(2000000),
            ["Sieve.SlimCs"] = () =>
            {
                var f = SlimScript.Compile<int, long>("n", SlimCs.Workloads.Sieve.Script);
                Assert.AreEqual(SlimCs.Workloads.Sieve.Native(2000000), f(2000000));
                return () => _sinkL = f(2000000);
            },
            // s += e in a loop (docs/PERF_NOTES.md (GC P1-4): a StringBuilder for the loop)
            ["Concat.Native"] = () => () => { var sb = new System.Text.StringBuilder(); for (int i = 0; i < 2000; i++) sb.Append((i & 15).ToString()); _sinkL = sb.ToString().Length; },
            ["Concat.SlimCs"] = () =>
            {
                var f = SlimScript.Compile<int, long>("n", "string s = \"\"; for (int i = 0; i < n; i++) s += i & 15; return s.Length;");
                Assert.AreEqual(2000 * 1 + 2000 * 6 / 16, f(2000));
                return () => _sinkL = f(2000);
            },
            ["Dict.Native"] = () => () => _sinkL = SlimCs.Workloads.DictCount.Native(200000),
            ["Dict.SlimCs"] = () =>
            {
                var f = SlimScript.Compile<int, long>("n", SlimCs.Workloads.DictCount.Script);
                Assert.AreEqual(SlimCs.Workloads.DictCount.Native(200000), f(200000));
                return () => _sinkL = f(200000);
            },
#if NET_4_6 || NET_UNITY_4_8
            // C# dynamic (DynamicProbe.cs): only with API Compatibility Level = .NET Framework
            ["Dynamic.Dyn"] = () =>
            {
                long expect = 0;
                for (int i = 0; i < 10000; i++) expect += 100 - (i & 7) + 5;
                Assert.AreEqual(expect + 3, DynamicBench.Run(10000));
                return () => _sinkL = DynamicBench.Run(10000);
            },
#endif
            // foreach over host collections (100k Dictionary<long, int> + 100k List<short>: not in SlimCs built-in hints, used by the player here): the struct enumerator in place vs IEnumerator<T>
            // Dict with IL2CPP method pointers: Dictionary<int, int>.TryGetValue / set_Item are the player's own code (HasOwnCode)
            ["Dict.SlimCsPtr"] = () => Ptr(() =>
            {
                var f = SlimScript.Compile<int, long>("n", SlimCs.Workloads.DictCount.Script);
                Assert.AreEqual(SlimCs.Workloads.DictCount.Native(200000), f(200000));
                return () => _sinkL = f(200000);
            }),
            // List<int> by index: Count / get_Item calls (delegate invokers vs method pointers)
            ["StaticField.Native"] = () => () => _sinkF = StaticNative(),
            ["StaticField.SlimCs"] = () => StaticField(true),
            ["StaticField.SlimCsRefl"] = () => StaticField(false),
            ["ListFor.Native"] = () => { var l = ListData(); return () => { long s = 0; for (int i = 0; i < l.Count; i++) s += l[i]; _sinkL = s; }; },
            ["ListFor.SlimCs"] = () => ListFor(),
            ["ListFor.SlimCsPtr"] = () => Ptr(ListFor),
            ["Foreach.Native"] = () =>
            {
                var (d, l) = ForeachData();
                return () => { long s = 0; foreach (var kv in d) s += kv.Value; foreach (var x in l) s += x; _sinkL = s; };
            },
            ["Probe.Fgs"] = () => { UnityEngine.Debug.Log(FgsProbe.Run()); return () => { }; },
            ["Probe.Stack"] = () => { UnityEngine.Debug.Log(StackProbe.Run()); return () => { }; },
            // host -> script calls through a generated relay (RelayBench.cs): Step(int) and Bump(ref int) 100k times each
            ["Relay.Native"] = () => () => _sinkL = Mover.Drive(new NativeMover(), RelayBench.N),
            ["Relay.SlimCs"] = () =>
            {
                var m = RelayBench.Make();
                Assert.AreEqual(Mover.Drive(new NativeMover(), RelayBench.N), Mover.Drive(m, RelayBench.N));
                return () => _sinkL = Mover.Drive(m, RelayBench.N);
            },
            // the parts: Step / Bump alone through the relay, and Step's delegate called directly (no relay)
            ["RelayStep.Native"] = () => () => _sinkL = Mover.DriveStep(new NativeMover(), RelayBench.N),
            ["RelayStep.SlimCs"] = () => { var m = RelayBench.Make(); return () => _sinkL = Mover.DriveStep(m, RelayBench.N); },
            ["RelayStep.SlimCsDelegate"] = () =>
            {
                var f = RelayBench.StepDelegate(RelayBench.Make(), out var so);
                return () => { long s = 0; for (int i = 0; i < RelayBench.N; i++) s += f(so, i); _sinkL = s; };
            },
            ["RelayBump.Native"] = () => () => _sinkL = Mover.DriveBump(new NativeMover(), RelayBench.N),
            ["RelayBump.SlimCs"] = () => { var m = RelayBench.Make(); return () => _sinkL = Mover.DriveBump(m, RelayBench.N); },
            ["Foreach.SlimCs"] = () => ForeachScript(true, false),          // the adapter (StructEnum, hinted for these types)
            ["Foreach.SlimCsIface"] = () => ForeachScript(false, false),    // IEnumerator<T>
            ["Foreach.SlimCsPtr"] = () => ForeachScript(true, true),        // the player's own MoveNext / Current by method pointer

            // delegate call overhead: many short calls
            ["Call.Native"] = () =>
            {
                Func<float, float> f = x => x * x + 1;
                return () => { float s = 0; for (int i = 0; i < 1_000_000; i++) s += f(i); _sinkD = s; };
            },
            ["Call.SlimCs"] = () =>
            {
                var f = SlimScript.Compile<float, float>("x", "x * x + 1");
                return () => { float s = 0; for (int i = 0; i < 1_000_000; i++) s += f(i); _sinkD = s; };
            },
        };

        static Action Wacs(SlimCs.Workloads.MiniRayWasm.Mode mode)
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var f = SlimCs.Workloads.MiniRayWasm.Load(mode);
            UnityEngine.Debug.Log($"[WACS] {mode} load: {sw.Elapsed.TotalMilliseconds:F1} ms");
            Assert.AreEqual(SlimCs.Workloads.MiniRay.Native(10), f(10));
            return () => _sinkL = f(10);
        }

        static List<int> Ints(int n) { var l = new List<int>(n); for (int i = 0; i < n; i++) l.Add(i); return l; }

        static int NativeLoop(int n)
        {
            int sum = 0;
            for (int i = 0; i < n; i++) sum += i & 7;
            return sum;
        }

        static int NativeFib(int n)
        {
            int a = 0, b = 1;
            for (int i = 0; i < n; i++) { int t = a + b; a = b; b = t; }
            return a;
        }

        static double NativeFloat(int n)
        {
            double s = 0;
            for (int i = 1; i <= n; i++) { double x = i; s += 1.0 / (x * x); }
            return s;
        }
    }

    /// <summary>Unity Test Framework + Performance Testing (results in perf JSON).</summary>
    public class VmPerfTests
    {
        internal const string SpanCommon = "int Sum(ReadOnlySpan<byte> v) { int t = 0; for (int i = 0; i < v.Length; i++) t += v[i]; return t; }\nvar a = new byte[4096]; for (int i = 0; i < a.Length; i++) a[i] = (byte)i;\nlong r = 0;\n";
        static int SpanSum(System.ReadOnlySpan<byte> v) { int t = 0; for (int i = 0; i < v.Length; i++) t += v[i]; return t; }
        internal static long SpanNative(int n)
        {
            var a = new byte[4096]; for (int i = 0; i < a.Length; i++) a[i] = (byte)i;
            long r = 0;
            for (int k = 0; k < n; k++) r += SpanSum(a.AsSpan(k & 1023, 16));
            return r;
        }

        static IEnumerable<object[]> Cases() { foreach (var n in Workloads.Names) yield return new object[] { n }; }

        [Test, Performance, TestCaseSource(nameof(Cases))]
        public void Perf(string name) => Bench.Run(name, Workloads.Get(name));
    }

    /// <summary>RuntimeUnitTestToolkit skips [Performance] tests, so this fixture runs the same workloads with a Stopwatch.</summary>
    [Category("Rutt")]
    public class VmBenchRutt
    {
        static IEnumerable<object[]> Cases() { foreach (var n in Workloads.Names) yield return new object[] { n }; }

        [Test, TestCaseSource(nameof(Cases))]
        public void Bench_(string name) { if (Bench.Enabled(name)) Bench.Run(name, Workloads.Get(name)); }
    }
}
