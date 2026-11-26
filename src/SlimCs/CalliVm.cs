using System;
using Unity.IL2CPP.CompilerServices;

namespace SlimCs.Experimental
{
    /// <summary>
    /// M2 experiment: direct-threaded dispatch via managed function pointers (calli), compared with the switch VM.
    /// Supports only the ops the numeric benchmarks use. Not thread-safe (single frame).
    /// </summary>
    public static unsafe class CalliVm
    {
        // handler: returns next ip, or null to stop. Jump targets are offsets from `code`.

        public static Func<int, int> CompileInt(string arg, string source)
        {
            var t = Translate(SlimScript.CompileProgram(source, arg, typeof(int), typeof(int)));
            return n => { t.Set(n); t.Exec(); return (int)t.Frame[0]; };
        }

        public static Func<int, double> CompileDouble(string arg, string source)
        {
            var t = Translate(SlimScript.CompileProgram(source, arg, typeof(int), typeof(double)));
            return n => { t.Set(n); t.Exec(); return BitConverter.Int64BitsToDouble(t.Frame[0]); };
        }

        sealed class Threaded
        {
            public nint[] Code = null!;
            public long[] Frame = null!;
            public int Param;

            public void Set(int v) => Frame[Param] = v;

            [Il2CppSetOption(Option.NullChecks, false)]
            [Il2CppSetOption(Option.ArrayBoundsChecks, false)]
            public void Exec()
            {
                fixed (nint* code = Code)
                fixed (long* s = Frame)
                {
                    nint* ip = code;
                    do ip = ((delegate*<nint*, long*, nint*, nint*>)(*ip))(ip, s, code);
                    while (ip != null);
                }
            }
        }

        static Threaded Translate(ScriptProgram p)
        {
            var src = p.Code;
            var dst = new nint[src.Length];
            for (int i = 0; i < src.Length;)
            {
                int op = src[i];
                dst[i] = Handler(op);
                for (int k = 1; k <= Op.Arity[op]; k++) dst[i + k] = src[i + k];
                i += Op.Arity[op] + 1;
            }
            var frame = new long[p.ValCount];
            Array.Copy(p.ConstInit, frame, p.ConstInit.Length);
            return new Threaded { Code = dst, Frame = frame, Param = p.ParamSlots[0] };
        }

        static nint Handler(int op) => op switch
        {
            Op.Ret => (nint)(delegate*<nint*, long*, nint*, nint*>)&Ret,
            Op.Jmp => (nint)(delegate*<nint*, long*, nint*, nint*>)&Jmp,
            Op.Const => (nint)(delegate*<nint*, long*, nint*, nint*>)&Const,
            Op.Mov => (nint)(delegate*<nint*, long*, nint*, nint*>)&Mov,
            Op.Mov2 => (nint)(delegate*<nint*, long*, nint*, nint*>)&Mov2,
            Op.AddI32 => (nint)(delegate*<nint*, long*, nint*, nint*>)&AddI32,
            Op.AndI32Imm => (nint)(delegate*<nint*, long*, nint*, nint*>)&AndI32Imm,
            Op.JGeI32 => (nint)(delegate*<nint*, long*, nint*, nint*>)&JGeI32,
            Op.JGtI32 => (nint)(delegate*<nint*, long*, nint*, nint*>)&JGtI32,
            Op.IncJLtI32 => (nint)(delegate*<nint*, long*, nint*, nint*>)&IncJLtI32,
            Op.IncJLeI32 => (nint)(delegate*<nint*, long*, nint*, nint*>)&IncJLeI32,
            Op.I32ToF64 => (nint)(delegate*<nint*, long*, nint*, nint*>)&I32ToF64,
            Op.MulF64 => (nint)(delegate*<nint*, long*, nint*, nint*>)&MulF64,
            Op.DivF64 => (nint)(delegate*<nint*, long*, nint*, nint*>)&DivF64,
            Op.AddF64 => (nint)(delegate*<nint*, long*, nint*, nint*>)&AddF64,
            _ => throw new NotSupportedException("CalliVm: " + Op.Names[op]),
        };

        static nint* Ret(nint* ip, long* s, nint* code) => null;
        static nint* Jmp(nint* ip, long* s, nint* code) => code + ip[1];
        static nint* Const(nint* ip, long* s, nint* code) { s[ip[1]] = (long)(uint)ip[2] | ((long)ip[3] << 32); return ip + 4; }
        static nint* Mov(nint* ip, long* s, nint* code) { s[ip[1]] = s[ip[2]]; return ip + 3; }
        static nint* Mov2(nint* ip, long* s, nint* code) { s[ip[1]] = s[ip[2]]; s[ip[3]] = s[ip[4]]; return ip + 5; }
        static nint* AddI32(nint* ip, long* s, nint* code) { *(int*)(s + ip[1]) = *(int*)(s + ip[2]) + *(int*)(s + ip[3]); return ip + 4; }
        static nint* AndI32Imm(nint* ip, long* s, nint* code) { *(int*)(s + ip[1]) = *(int*)(s + ip[2]) & (int)ip[3]; return ip + 4; }
        static nint* JGeI32(nint* ip, long* s, nint* code) => *(int*)(s + ip[1]) >= *(int*)(s + ip[2]) ? code + ip[3] : ip + 4;
        static nint* JGtI32(nint* ip, long* s, nint* code) => *(int*)(s + ip[1]) > *(int*)(s + ip[2]) ? code + ip[3] : ip + 4;
        static nint* IncJLtI32(nint* ip, long* s, nint* code) => ++*(int*)(s + ip[1]) < *(int*)(s + ip[2]) ? code + ip[3] : ip + 4;
        static nint* IncJLeI32(nint* ip, long* s, nint* code) => ++*(int*)(s + ip[1]) <= *(int*)(s + ip[2]) ? code + ip[3] : ip + 4;
        static nint* I32ToF64(nint* ip, long* s, nint* code) { *(double*)(s + ip[1]) = *(int*)(s + ip[2]); return ip + 3; }
        static nint* MulF64(nint* ip, long* s, nint* code) { *(double*)(s + ip[1]) = *(double*)(s + ip[2]) * *(double*)(s + ip[3]); return ip + 4; }
        static nint* DivF64(nint* ip, long* s, nint* code) { *(double*)(s + ip[1]) = *(double*)(s + ip[2]) / *(double*)(s + ip[3]); return ip + 4; }
        static nint* AddF64(nint* ip, long* s, nint* code) { *(double*)(s + ip[1]) = *(double*)(s + ip[2]) + *(double*)(s + ip[3]); return ip + 4; }
    }
}
