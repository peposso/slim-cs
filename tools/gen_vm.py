# Generates src/SlimCs/Op.g.cs and src/SlimCs/Vm.g.cs.  Run: python tools/gen_vm.py
import os
root = os.path.join(os.path.dirname(__file__), '..', 'src', 'SlimCs')
K = {'I32': 'int', 'I64': 'long', 'F32': 'float', 'F64': 'double'}
ops = []  # (name, operand count, body)
def r(t, i): return f'*({t}*)(s + ip[{i}])'
def add(name, n, body): ops.append((name, n, body))

add('Ret', 0, 'return;')
# C# calls: CallW lo hi n ops... (wrapper fn pointer), CallR site n ops... (reflection CallSite in pool)
add('CallW', 3, '((delegate*<byte*, object?[], int*, void>)(void*)((ulong)(uint)ip[1] | ((ulong)(uint)ip[2] << 32)))(s, refs, ip + 4); ip += 4 + ip[3]; continue;')
add('CallD', 2, 'System.Runtime.CompilerServices.Unsafe.As<Invoker>(pool[ip[1]])!.Invoke(s, refs, ip + 3); ip += 3 + ip[2]; continue;')
# object <-> raw pointer in a value slot (IL2CPP method-pointer calls take objects as pointers)
add('RefToPtr', 2, 'System.Runtime.CompilerServices.Unsafe.Write(s + ip[1], System.Runtime.CompilerServices.Unsafe.As<object?, System.IntPtr>(ref refs[ip[2]]));')
add('PtrToRef', 2, 'refs[ip[1]] = System.Runtime.CompilerServices.Unsafe.As<System.IntPtr, object?>(ref *(System.IntPtr*)(s + ip[2]));')
add('CallR', 2, 'Interop.Invoke((CallSite)pool[ip[1]]!, s, refs, ip + 3); ip += 3 + ip[2]; continue;')
add('ZeroBytes', 2, 'System.Runtime.CompilerServices.Unsafe.InitBlockUnaligned(s + ip[1], 0, (uint)ip[2]);')
add('RefEq', 3, '*(int*)(s + ip[1]) = ReferenceEquals(refs[ip[2]], refs[ip[3]]) ? 1 : 0;')
add('RefNe', 3, '*(int*)(s + ip[1]) = ReferenceEquals(refs[ip[2]], refs[ip[3]]) ? 0 : 1;')
add('Jmp', 1, 'ip = code + ip[1]; continue;')
add('JmpIf', 2, f'if ({r("int",1)} != 0) {{ ip = code + ip[2]; continue; }}')
add('JmpIfNot', 2, f'if ({r("int",1)} == 0) {{ ip = code + ip[2]; continue; }}')
add('Mov', 2, '*(long*)(s + ip[1]) = *(long*)(s + ip[2]);')
add('Mov2', 4, '*(long*)(s + ip[1]) = *(long*)(s + ip[2]); *(long*)(s + ip[3]) = *(long*)(s + ip[4]);')
add('Mov4', 2, '*(int*)(s + ip[1]) = *(int*)(s + ip[2]);')
add('Mov4x2', 4, '*(int*)(s + ip[1]) = *(int*)(s + ip[2]); *(int*)(s + ip[3]) = *(int*)(s + ip[4]);')
add('Const4', 2, '*(int*)(s + ip[1]) = ip[2];')
# narrow struct fields (bool: 1 byte, char: 2 bytes) <-> int slots
add('LdU8', 2, '*(int*)(s + ip[1]) = *(s + ip[2]);')
add('StU8', 2, '*(s + ip[1]) = (byte)*(int*)(s + ip[2]);')
add('LdU16', 2, '*(int*)(s + ip[1]) = *(ushort*)(s + ip[2]);')
add('StU16', 2, '*(ushort*)(s + ip[1]) = (ushort)*(int*)(s + ip[2]);')
add('MovBytes', 3, 'System.Runtime.CompilerServices.Unsafe.CopyBlockUnaligned(s + ip[1], s + ip[2], (uint)ip[3]);')
add('MovRef', 2, 'refs[ip[1]] = refs[ip[2]];')
add('Const', 3, '*(long*)(s + ip[1]) = (long)(uint)ip[2] | ((long)ip[3] << 32);')
add('ConstRef', 2, 'refs[ip[1]] = pool[ip[2]];')
for k, t in K.items():
    for name, o in [('Add', '+'), ('Sub', '-'), ('Mul', '*'), ('Div', '/'), ('Rem', '%')]:
        add(name + k, 3, f'{r(t,1)} = {r(t,2)} {o} {r(t,3)};')
    add('Neg' + k, 2, f'{r(t,1)} = -{r(t,2)};')
    for name, o in [('Lt', '<'), ('Le', '<='), ('Gt', '>'), ('Ge', '>='), ('Eq', '=='), ('Ne', '!=')]:
        add(name + k, 3, f'{r("int",1)} = {r(t,2)} {o} {r(t,3)} ? 1 : 0;')
for k in ['I32', 'I64']:
    t = K[k]
    for name, o in [('And', '&'), ('Or', '|'), ('Xor', '^')]:
        add(name + k, 3, f'{r(t,1)} = {r(t,2)} {o} {r(t,3)};')
    add('Shl' + k, 3, f'{r(t,1)} = {r(t,2)} << {r("int",3)};')
    add('Shr' + k, 3, f'{r(t,1)} = {r(t,2)} >> {r("int",3)};')
    add('Not' + k, 2, f'{r(t,1)} = ~{r(t,2)};')
add('NotB', 2, f'{r("int",1)} = {r("int",2)} ^ 1;')
add('AddI32Imm', 3, f'{r("int",1)} = {r("int",2)} + ip[3];')
for name, o in [('Sub', '-'), ('Mul', '*'), ('And', '&'), ('Or', '|'), ('Xor', '^'), ('Shl', '<<'), ('Shr', '>>')]:
    add(name + 'I32Imm', 3, f'{r("int",1)} = {r("int",2)} {o} ip[3];')
add('IncI32', 1, f'({r("int",1)})++;')
for name, o in [('Lt', '<'), ('Le', '<='), ('Gt', '>'), ('Ge', '>='), ('Eq', '=='), ('Ne', '!=')]:
    add(f'J{name}I32', 3, f'if ({r("int",1)} {o} {r("int",2)}) {{ ip = code + ip[3]; continue; }}')
    add(f'J{name}I32Imm', 3, f'if ({r("int",1)} {o} ip[2]) {{ ip = code + ip[3]; continue; }}')
# loop back-edge: ++i; if (i < n) goto top
for name, o in [('Lt', '<'), ('Le', '<=')]:
    add(f'IncJ{name}I32', 3, f'if (++({r("int",1)}) {o} {r("int",2)}) {{ ip = code + ip[3]; continue; }}')
    add(f'IncJ{name}I32Imm', 3, f'if (++({r("int",1)}) {o} ip[2]) {{ ip = code + ip[3]; continue; }}')
for a, ta in K.items():
    for b, tb in K.items():
        if a != b:
            add(f'{a}To{b}', 2, f'{r(tb,1)} = ({tb}){r(ta,2)};')
add('ToChar', 2, f'{r("int",1)} = (char){r("int",2)};')
add('Concat', 3, 'refs[ip[1]] = string.Concat((string?)refs[ip[2]], (string?)refs[ip[3]]);')
add('StrEq', 3, f'{r("int",1)} = (string?)refs[ip[2]] == (string?)refs[ip[3]] ? 1 : 0;')
add('StrNe', 3, f'{r("int",1)} = (string?)refs[ip[2]] != (string?)refs[ip[3]] ? 1 : 0;')
for k, t in K.items():
    add('ToStr' + k, 2, f'refs[ip[1]] = ({r(t,2)}).ToString();')
add('ToStrBool', 2, f'refs[ip[1]] = VmHelpers.BoolToString({r("int",2)});')
add('ToStrChar', 2, f'refs[ip[1]] = ((char){r("int",2)}).ToString();')
# arrays (appended last: the arithmetic blocks above rely on fixed strides)
# element access by storage width; the array is reinterpreted (Unsafe.As) so one op serves int[]/float[]/enum[]...
U = 'System.Runtime.CompilerServices.Unsafe'
add('LdAddr', 2, '*(long*)(s + ip[1]) = (long)(s + ip[2]);')
# lambdas: refs[ip[3]] caches the delegate (one per frame); pool[ip[2]] is the LambdaInfo
add('MkLambda', 3, 'refs[ip[1]] = refs[ip[3]] ?? (refs[ip[3]] = ((LambdaInfo)pool[ip[2]]!).Create(code, s, refs, pool));')
# checked reference cast (foreach over non-generic IEnumerable into a typed variable): pool[ip[3]] is the Type
add('CastRef', 3, 'refs[ip[1]] = VmHelpers.CastRef(refs[ip[2]], (System.Type)pool[ip[3]]!);')
# exceptions: finally blocks are subroutines (return offset in an int slot); throw / rethrow a reference slot
add('CallFin', 2, '*(int*)(s + ip[1]) = (int)(ip - code) + 3; ip = code + ip[2]; continue;')
add('RetFin', 1, 'ip = code + *(int*)(s + ip[1]); continue;')
add('Throw', 1, 'VmHelpers.Throw(refs[ip[1]]);')
add('Rethrow', 1, 'VmHelpers.Rethrow(refs[ip[1]]);')
add('NewArr', 3, 'refs[ip[1]] = System.Array.CreateInstance((System.Type)pool[ip[2]]!, *(int*)(s + ip[3]));')
add('ArrLen', 2, f'*(int*)(s + ip[1]) = VmHelpers.Arr(refs[ip[2]]).Length;')
def chk(t, a): return f'var a = {U}.As<{t}>(refs[ip[{a}]]); uint i = (uint)*(int*)(s + ip[{a + 1}]); if (a == null || i >= (uint)a.Length) VmHelpers.ThrowIndex(a); '
for n, t, ld, st in [('4', 'int[]', '*(int*)(s + ip[1]) = a[i];', 'a[i] = *(int*)(s + ip[3]);'),
                     ('8', 'long[]', '*(long*)(s + ip[1]) = a[i];', 'a[i] = *(long*)(s + ip[3]);'),
                     ('U8', 'byte[]', '*(int*)(s + ip[1]) = a[i];', 'a[i] = (byte)*(int*)(s + ip[3]);'),
                     ('U16', 'ushort[]', '*(int*)(s + ip[1]) = a[i];', 'a[i] = (ushort)*(int*)(s + ip[3]);'),
                     ('Ref', 'object?[]', 'refs[ip[1]] = a[i];', 'a[i] = refs[ip[3]];')]:
    add('LdElem' + n, 3, '{ ' + chk(t, 2) + ld + ' }')
    add('StElem' + n, 3, '{ ' + chk(t, 1) + st + ' }')
# structs: ip[4] = element size
add('LdElemS', 4, '{ ' + chk('byte[]', 2) + U + '.CopyBlockUnaligned(ref *(s + ip[1]), ref ' + U + '.Add(ref a[0], (int)i * ip[4]), (uint)ip[4]); }')
add('StElemS', 4, '{ ' + chk('byte[]', 1) + U + '.CopyBlockUnaligned(ref ' + U + '.Add(ref a[0], (int)i * ip[4]), ref *(s + ip[3]), (uint)ip[4]); }')

H = '// <auto-generated> by tools/gen_vm.py. Do not edit. </auto-generated>\n#nullable enable\n'
with open(os.path.join(root, 'Op.g.cs'), 'w', newline='\n') as f:
    f.write(H + 'namespace SlimCs\n{\n    internal static class Op\n    {\n')
    for i, (n, c, _) in enumerate(ops):
        f.write(f'        public const int {n} = {i};\n')
    f.write('        public static readonly byte[] Arity = { ' + ', '.join(str(c) for _, c, _ in ops) + ' };\n')
    f.write('        public static readonly string[] Names = { ' + ', '.join(f'"{n}"' for n, _, _ in ops) + ' };\n')
    f.write('    }\n}\n')
EH_ONLY = {'CallFin', 'RetFin', 'Throw', 'Rethrow'}  # only programs with `try` emit them, and those run on ExecEh

def cases(indent, eh):
    out = []
    for n, c, body in ops:
        if n in EH_ONLY and not eh:
            continue  # keep the plain loop exactly as it was: extra cases cost the hot switch (IL2CPP/MSVC, measured)
        tail = f' ip += {c + 1}; continue;' if not body.startswith('return') and not body.startswith('ip = ') and not body.endswith('continue;') else ''
        out.append(f'{indent}case Op.{n}: {body}{tail}\n')
    out.append(f'{indent}default: VmHelpers.BadOpcode(*ip); return;\n')
    return ''.join(out)
with open(os.path.join(root, 'Vm.g.cs'), 'w', newline='\n') as f:
    f.write(H + '''using Unity.IL2CPP.CompilerServices;

namespace SlimCs
{
    internal static unsafe class Vm
    {
        [Il2CppSetOption(Option.NullChecks, false)]
        [Il2CppSetOption(Option.ArrayBoundsChecks, false)]
        public static void Exec(int* code, byte* s, object?[] refs, object?[] pool, int entry = 0)
        {
            int* ip = code + entry;
            try
            {
                while (true)
                {
                    switch (*ip)
                    {
''' + cases('                        ', False) + '''                    }
                }
            }
            catch (System.Exception) { throw; } // the try changes MSVC's code layout of the loop: faster on IL2CPP (measured)
        }

        /// <summary>Same VM with try/catch around the dispatch loop: only programs that contain `try` use it.</summary>
        [Il2CppSetOption(Option.NullChecks, false)]
        [Il2CppSetOption(Option.ArrayBoundsChecks, false)]
        public static void ExecEh(int* code, byte* s, object?[] refs, object?[] pool, int entry, EhEntry[] eh)
        {
            int* ip = code + entry;
            while (true)
            {
                try
                {
                    while (true)
                    {
                        switch (*ip)
                        {
''' + cases('                            ', True) + '''                        }
                    }
                }
                catch (System.Exception ex)
                {
                    int h = VmHelpers.FindHandler(eh, entry, (int)(ip - code), ex);
                    if (h < 0) throw;
                    refs[eh[h].ExRef] = ex;
                    ip = code + eh[h].Handler;
                }
            }
        }
    }
}
''')
print(len(ops), 'ops')
