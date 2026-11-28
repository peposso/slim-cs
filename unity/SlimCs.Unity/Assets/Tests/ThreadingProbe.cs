// Experiment: switch dispatch vs call threading (an array of handler function pointers, one per instruction).
// A tiny register VM with the same instruction set and the same program for every dispatcher.
// The same file is used by bench/SlimCs.Benchmarks (CoreCLR) and unity/SlimCs.Unity/Assets/Tests: keep the copies equal.
using System;
using System.Reflection;
using System.Runtime.InteropServices;

namespace SlimCs.Workloads
{
    public static unsafe class ThreadingProbe
    {
        // ops: operands are register indices (r[]) unless noted; jumps are absolute code offsets
        const int Const = 0;   // dst imm
        const int Add = 1;     // dst a b
        const int MulImm = 2;  // dst a imm
        const int AndImm = 3;  // dst a imm
        const int AddImm = 4;  // dst a imm
        const int JLt = 5;     // a b delta    (if r[a] < r[b] goto ip + delta)
        const int Xor = 6;     // dst a b
        const int ShrImm = 7;  // dst a imm
        const int Ret = 8;     // -

        // s = 0; i = 0; while (i < n) { t = (i * 3) & 7; s = s + t; u = s >> 3; s = s ^ u; i = i + 1; }   r0 = n, r1 = s, r2 = i, r3 = t, r4 = u
        static readonly int[] Program =
        {
            Const, 1, 0,          // 0
            Const, 2, 0,          // 3
            JLt, 2, 0, 5,         // 6: if i < n goto 11
            Ret,                  // 10
            MulImm, 3, 2, 3,      // 11
            AndImm, 3, 3, 7,      // 15
            Add, 1, 1, 3,         // 19
            ShrImm, 4, 1, 3,      // 23
            Xor, 1, 1, 4,         // 27
            AddImm, 2, 2, 1,      // 31
            JLt, 2, 0, -24,       // 35: goto 11
            Ret,                  // 39
        };

        public static long Native(int n)
        {
            long s = 0;
            for (long i = 0; i < n; i++) { long t = (i * 3) & 7; s += t; s ^= s >> 3; }
            return s;
        }

        static int* _code;
        static void** _fns;      // handler per code offset (managed function pointers)
        static void** _natives;  // handler per code offset (IL2CPP native method pointers), null elsewhere

        static void Init()
        {
            if (_code != null) return;
            int len = Program.Length;
            _code = (int*)Marshal.AllocHGlobal(len * 4);
            for (int i = 0; i < len; i++) _code[i] = Program[i];
            _fns = (void**)Marshal.AllocHGlobal(len * sizeof(void*));
            _natives = (void**)Marshal.AllocHGlobal(len * sizeof(void*));
            // (an array of delegate*<> crashes il2cpp.exe: keep them as void*)
            var table = stackalloc void*[9];
            table[0] = (delegate*<int*, long*, int*>)&HConst; table[1] = (delegate*<int*, long*, int*>)&HAdd;
            table[2] = (delegate*<int*, long*, int*>)&HMulImm; table[3] = (delegate*<int*, long*, int*>)&HAndImm;
            table[4] = (delegate*<int*, long*, int*>)&HAddImm; table[5] = (delegate*<int*, long*, int*>)&HJLt;
            table[6] = (delegate*<int*, long*, int*>)&HXor; table[7] = (delegate*<int*, long*, int*>)&HShrImm;
            table[8] = (delegate*<int*, long*, int*>)&HRet;
            string[] names = { nameof(HConst), nameof(HAdd), nameof(HMulImm), nameof(HAndImm), nameof(HAddImm), nameof(HJLt), nameof(HXor), nameof(HShrImm), nameof(HRet) };
            var nat = new void*[9];
            if (SlimBindings.IsIl2Cpp)
                for (int k = 0; k < 9; k++)
                {
                    var mi = typeof(ThreadingProbe).GetMethod(names[k], BindingFlags.NonPublic | BindingFlags.Static)!;
                    nat[k] = *(void**)mi.MethodHandle.Value; // MethodInfo::methodPointer
                }
            for (int ip = 0; ip < len;)
            {
                int op = _code[ip];
                _fns[ip] = table[op];
                _natives[ip] = nat[op];
                ip += op == Ret ? 1 : op == Const ? 3 : 4;
            }
        }

        // ---- switch dispatch ----
        public static long Switch(int n)
        {
            Init();
            long* r = stackalloc long[8];
            r[0] = n;
            int* code = _code, ip = code;
            while (true)
            {
                switch (*ip)
                {
                    case Const: r[ip[1]] = ip[2]; ip += 3; continue;
                    case Add: r[ip[1]] = r[ip[2]] + r[ip[3]]; ip += 4; continue;
                    case MulImm: r[ip[1]] = r[ip[2]] * ip[3]; ip += 4; continue;
                    case AndImm: r[ip[1]] = r[ip[2]] & ip[3]; ip += 4; continue;
                    case AddImm: r[ip[1]] = r[ip[2]] + ip[3]; ip += 4; continue;
                    case JLt: ip = r[ip[1]] < r[ip[2]] ? ip + ip[3] : ip + 4; continue;
                    case Xor: r[ip[1]] = r[ip[2]] ^ r[ip[3]]; ip += 4; continue;
                    case ShrImm: r[ip[1]] = r[ip[2]] >> ip[3]; ip += 4; continue;
                    case Ret: return r[1];
                }
            }
        }

        // ---- call threading: handlers return the next instruction (null: return) ----
        static int* HConst(int* ip, long* r) { r[ip[1]] = ip[2]; return ip + 3; }
        static int* HAdd(int* ip, long* r) { r[ip[1]] = r[ip[2]] + r[ip[3]]; return ip + 4; }
        static int* HMulImm(int* ip, long* r) { r[ip[1]] = r[ip[2]] * ip[3]; return ip + 4; }
        static int* HAndImm(int* ip, long* r) { r[ip[1]] = r[ip[2]] & ip[3]; return ip + 4; }
        static int* HAddImm(int* ip, long* r) { r[ip[1]] = r[ip[2]] + ip[3]; return ip + 4; }
        static int* HJLt(int* ip, long* r) => r[ip[1]] < r[ip[2]] ? ip + ip[3] : ip + 4;
        static int* HXor(int* ip, long* r) { r[ip[1]] = r[ip[2]] ^ r[ip[3]]; return ip + 4; }
        static int* HShrImm(int* ip, long* r) { r[ip[1]] = r[ip[2]] >> ip[3]; return ip + 4; }
        static int* HRet(int* ip, long* r) => null;

        /// <summary>C# function pointers (delegate*): on IL2CPP a managed function pointer is the MethodInfo*.</summary>
        public static long FnPtr(int n)
        {
            Init();
            long* r = stackalloc long[8];
            r[0] = n;
            int* code = _code, ip = code;
            void** fns = _fns;
            while (ip != null) ip = ((delegate*<int*, long*, int*>)fns[ip - code])(ip, r);
            return r[1];
        }

        // ---- tail threading: each handler calls the next one itself (an indirect call site per handler, so the branch
        // predictor sees per-instruction history; a C compiler can make them jumps). Every 256 steps it returns to the
        // loop so the native stack stays bounded when the calls are not turned into jumps.
        // handler of ip: *(void**)(2 * ip + bias), bias = fns - 2 * code (4-byte code words, 8-byte handler slots)
        static int* Next(int* ip, long* r, long bias, int left) =>
            left == 0 ? ip : ((delegate*<int*, long*, long, int, int*>)(*(void**)((long)ip * 2 + bias)))(ip, r, bias, left - 1);
        static int* TConst(int* ip, long* r, long b, int k) { r[ip[1]] = ip[2]; return Next(ip + 3, r, b, k); }
        static int* TAdd(int* ip, long* r, long b, int k) { r[ip[1]] = r[ip[2]] + r[ip[3]]; return Next(ip + 4, r, b, k); }
        static int* TMulImm(int* ip, long* r, long b, int k) { r[ip[1]] = r[ip[2]] * ip[3]; return Next(ip + 4, r, b, k); }
        static int* TAndImm(int* ip, long* r, long b, int k) { r[ip[1]] = r[ip[2]] & ip[3]; return Next(ip + 4, r, b, k); }
        static int* TAddImm(int* ip, long* r, long b, int k) { r[ip[1]] = r[ip[2]] + ip[3]; return Next(ip + 4, r, b, k); }
        static int* TJLt(int* ip, long* r, long b, int k) => Next(r[ip[1]] < r[ip[2]] ? ip + ip[3] : ip + 4, r, b, k);
        static int* TXor(int* ip, long* r, long b, int k) { r[ip[1]] = r[ip[2]] ^ r[ip[3]]; return Next(ip + 4, r, b, k); }
        static int* TShrImm(int* ip, long* r, long b, int k) { r[ip[1]] = r[ip[2]] >> ip[3]; return Next(ip + 4, r, b, k); }
        static int* TRet(int* ip, long* r, long b, int k) => null;
        static void** _tails;

        public static long Tail(int n)
        {
            Init();
            if (_tails == null)
            {
                var tt = stackalloc void*[9];
                tt[0] = (delegate*<int*, long*, long, int, int*>)&TConst; tt[1] = (delegate*<int*, long*, long, int, int*>)&TAdd;
                tt[2] = (delegate*<int*, long*, long, int, int*>)&TMulImm; tt[3] = (delegate*<int*, long*, long, int, int*>)&TAndImm;
                tt[4] = (delegate*<int*, long*, long, int, int*>)&TAddImm; tt[5] = (delegate*<int*, long*, long, int, int*>)&TJLt;
                tt[6] = (delegate*<int*, long*, long, int, int*>)&TXor; tt[7] = (delegate*<int*, long*, long, int, int*>)&TShrImm;
                tt[8] = (delegate*<int*, long*, long, int, int*>)&TRet;
                var tails = (void**)Marshal.AllocHGlobal(Program.Length * sizeof(void*));
                for (int ip = 0; ip < Program.Length;) { int op = _code[ip]; tails[ip] = tt[op]; ip += op == Ret ? 1 : op == Const ? 3 : 4; }
                _tails = tails;
            }
            long* r = stackalloc long[8];
            r[0] = n;
            int* ip2 = _code;
            long bias = (long)_tails - 2 * (long)_code;
            while (ip2 != null) ip2 = ((delegate*<int*, long*, long, int, int*>)(*(void**)((long)ip2 * 2 + bias)))(ip2, r, bias, 256);
            return r[1];
        }

        /// <summary>IL2CPP only: the handlers' native code called directly (C calling convention, MethodInfo* last).</summary>
        public static long NativePtr(int n)
        {
            Init();
            if (!SlimBindings.IsIl2Cpp) return Switch(n);
            long* r = stackalloc long[8];
            r[0] = n;
            int* code = _code, ip = code;
            void** fns = _natives;
            while (ip != null)
            {
                int at = (int)(ip - code);
                ip = ((delegate* unmanaged[Cdecl]<int*, long*, IntPtr, int*>)fns[at])(ip, r, IntPtr.Zero);
            }
            return r[1];
        }
    }
}
