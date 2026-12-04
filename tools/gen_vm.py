# Generates SlimCs/Op.g.cs and SlimCs/Vm.g.cs.  Run: python SlimCs/tools/gen_vm.py
import os, re
root = os.path.join(os.path.dirname(__file__), '..', 'src', 'SlimCs')
K = {'I32': 'int', 'I64': 'long', 'F32': 'float', 'F64': 'double'}
ops = []  # (name, operand count, body)
# Rare instructions run outside the hot switch: `Ext sub operands...` calls VmExt.Run, which switches on the sub-opcode.
# Moving an instruction between the hot switch and Ext is editing this set (the compiler emits by name either way).
# Not for jumps (VmExt has no code base) or the arithmetic blocks (their numbering has fixed strides).
EXT = {
    'EnvClose', 'MkClosure', 'EnvCloseFn', 'MkIter', 'IterYield', 'IterEnd', 'MkAsync', 'AsyncAwait', 'AsyncDone', 'AsyncAwaitB',
    'Box', 'Unbox', 'IsInst', 'AsRef', 'ToStrRef',
    'ToI8', 'ToI16',
    'DivU64', 'RemU64', 'ShrU64', 'LtU64', 'LeU64',
    'U32ToF32', 'U32ToF64', 'U64ToF32', 'U64ToF64', 'F32ToU64', 'F64ToU64', 'F32ToU32', 'F64ToU32', 'ToStrU32', 'ToStrU64',
    'ChkAddI32', 'ChkSubI32', 'ChkMulI32', 'ChkAddI64', 'ChkSubI64', 'ChkMulI64', 'ChkAddU32', 'ChkSubU32', 'ChkMulU32', 'ChkAddU64', 'ChkSubU64', 'ChkMulU64',
    'ChkNegI32', 'ChkNegI64', 'ChkConv',
    'StStS', 'StStRef', 'Step', 'ClsMethod', 'LdOF4X', 'LdOF8X', 'LdOFRefX', 'LdOFSX', 'StOF4X', 'StOF8X', 'StOFRefX', 'StOFSX', 'CloneBox', 'LdElemBox', 'StElemBox', 'IsNotNull',
}
def r(t, i): return f'*({t}*)(s + ip[{i}])'
# A store into a reference slot goes through RefSlot[] (the same memory as the object?[]): IL2CPP puts an array covariance
# check (ArrayElementTypeCheck) on every store into an object[] it cannot prove exact; a struct array has none.
STORE_REF = re.compile(r'refs\[ip\[(\d)\]\] = ')
def add(name, n, body): ops.append((name, n, STORE_REF.sub(lambda m: 'System.Runtime.CompilerServices.Unsafe.As<RefSlot[]>(refs)[ip[' + m.group(1) + ']].V = ', body)))

add('Ret', 0, 'return;')
# C# calls: CallW lo hi n ops... (wrapper fn pointer), CallR site n ops... (reflection CallSite in pool)
add('CallW', 3, '((delegate*<byte*, object?[], int*, void>)(void*)((ulong)(uint)ip[1] | ((ulong)(uint)ip[2] << 32)))(s, refs, ip + 4); ip += 4 + ip[3]; continue;')
add('CallD', 2, 'System.Runtime.CompilerServices.Unsafe.As<Invoker>(pool[ip[1]])!.Invoke(s, refs, ip + 3); ip += 3 + ip[2]; continue;')
# object <-> raw pointer in a value slot (IL2CPP method-pointer calls take objects as pointers)
add('RefToPtr', 2, 'System.Runtime.CompilerServices.Unsafe.Write(s + ip[1], System.Runtime.CompilerServices.Unsafe.As<object?, System.IntPtr>(ref refs[ip[2]]));')
# the receiver of a method-pointer call: as RefToPtr, but null throws NullReferenceException (the callee would crash)
add('RecvPtr', 2, 'if (refs[ip[2]] == null) VmHelpers.ThrowNull(s, (int)(ip - code)); System.Runtime.CompilerServices.Unsafe.Write(s + ip[1], System.Runtime.CompilerServices.Unsafe.As<object?, System.IntPtr>(ref refs[ip[2]]));')
# the same for a receiver that is already a raw pointer (the object result of the previous call: sb.Append(a).Append(b))
add('ChkPtr', 1, 'if (*(long*)(s + ip[1]) == 0) VmHelpers.ThrowNull(s, (int)(ip - code));')
add('PtrToRef', 2, 'refs[ip[1]] = System.Runtime.CompilerServices.Unsafe.As<System.IntPtr, object?>(ref *(System.IntPtr*)(s + ip[2]));')
add('CallR', 2, 'Interop.Invoke((CallSite)pool[ip[1]]!, s, refs, ip + 3); ip += 3 + ip[2]; continue;')
add('ZeroBytes', 2, 'System.Runtime.CompilerServices.Unsafe.InitBlockUnaligned(s + ip[1], 0, (uint)ip[2]);')
add('RefEq', 3, '*(int*)(s + ip[1]) = ReferenceEquals(refs[ip[2]], refs[ip[3]]) ? 1 : 0;')
add('RefNe', 3, '*(int*)(s + ip[1]) = ReferenceEquals(refs[ip[2]], refs[ip[3]]) ? 0 : 1;')
add('Jmp', 1, 'ip = code + ip[1]; continue;')
add('JmpIf', 2, f'if ({r("int",1)} != 0) {{ ip = code + ip[2]; continue; }}')
add('JmpIfNot', 2, f'if ({r("int",1)} == 0) {{ ip = code + ip[2]; continue; }}')
add('Mov', 2, '*(long*)(s + ip[1]) = *(long*)(s + ip[2]);')
# multi-store ops read their operands once: MSVC reloads ip[] after a store (it may alias the code)
add('Mov2', 4, '{ byte* d0 = s + ip[1], a0 = s + ip[2], d1 = s + ip[3], a1 = s + ip[4]; *(long*)d0 = *(long*)a0; *(long*)d1 = *(long*)a1; }')
add('Mov4', 2, '*(int*)(s + ip[1]) = *(int*)(s + ip[2]);')
add('Mov4x2', 4, '{ byte* d0 = s + ip[1], a0 = s + ip[2], d1 = s + ip[3], a1 = s + ip[4]; *(int*)d0 = *(int*)a0; *(int*)d1 = *(int*)a1; }')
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
for name, o in [('Lt', '<'), ('Le', '<='), ('Gt', '>'), ('Ge', '>='), ('Eq', '=='), ('Ne', '!=')]:
    add(f'J{name}I64', 3, f'if ({r("long",1)} {o} {r("long",2)}) {{ ip = code + ip[3]; continue; }}')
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
# int / char: small values from a cache (HUD / log numbers do not allocate; docs/PERF_NOTES.md (GC P2-3))
for k, t in K.items():
    if k == 'I32': add('ToStrI32', 2, f'refs[ip[1]] = SmallStrings.IntToString({r("int",2)});')
    else: add('ToStr' + k, 2, f'refs[ip[1]] = SmallStrings.{ {"I64": "Long", "F32": "Float", "F64": "Double"}[k] }ToString({r(t,2)});')
add('ToStrBool', 2, f'refs[ip[1]] = VmHelpers.BoolToString({r("int",2)});')
add('ToStrChar', 2, f'refs[ip[1]] = SmallStrings.CharToString({r("int",2)});')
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
# SpanIx dst i off len: the array index of span element i (Parser.SpanVar)
add('SpanIx', 4, '{ uint k = (uint)*(int*)(s + ip[2]); if (k >= (uint)*(int*)(s + ip[4])) VmHelpers.ThrowSpanIndex(s, (int)(ip - code)); *(int*)(s + ip[1]) = *(int*)(s + ip[3]) + (int)k; }')
# SpanChk dst start len n: dst = start after checking start (and len, -1: the rest) lie in n elements
add('SpanChk', 4, '{ int st = *(int*)(s + ip[2]), ln = *(int*)(s + ip[3]), nn = *(int*)(s + ip[4]); if ((uint)st > (uint)nn || (ln >= 0 ? (uint)ln > (uint)(nn - st) : ln != -1)) VmHelpers.ThrowSpanRange(s, (int)(ip - code)); *(int*)(s + ip[1]) = st; }')
add('ArrLen', 2, f'*(int*)(s + ip[1]) = VmHelpers.Arr(refs[ip[2]]).Length;')
def chk(t, a): return f'var a = {U}.As<{t}>(refs[ip[{a}]]); uint i = (uint)*(int*)(s + ip[{a + 1}]); if (a == null || i >= (uint)a.Length) VmHelpers.ThrowIndex(a, s, (int)(ip - code)); '
for n, t, ld, st in [('4', 'int[]', '*(int*)(s + ip[1]) = a[i];', 'a[i] = *(int*)(s + ip[3]);'),
                     ('8', 'long[]', '*(long*)(s + ip[1]) = a[i];', 'a[i] = *(long*)(s + ip[3]);'),
                     ('U8', 'byte[]', '*(int*)(s + ip[1]) = a[i];', 'a[i] = (byte)*(int*)(s + ip[3]);'),
                     ('U16', 'ushort[]', '*(int*)(s + ip[1]) = a[i];', 'a[i] = (ushort)*(int*)(s + ip[3]);'),
                     ('Ref', 'object?[]', 'refs[ip[1]] = a[i];', 'a[i] = refs[ip[3]];')]:
    add('LdElem' + n, 3, '{ ' + chk(t, 2) + ld + ' }')
    add('StElem' + n, 3, '{ ' + chk(t, 1) + st + ' }')
# a[i] < x / a[i] > x then branch: J{Lt,Gt}Elem4 arr idx x target (QSort's partition loops)
for nm, o in [('Lt', '<'), ('Gt', '>')]:
    add(f'J{nm}Elem4', 4, '{ ' + chk('int[]', 1) + f'if (a[i] {o} {r("int",3)}) {{ ip = code + ip[4]; continue; }} }}')
# List<T>.Count / list[i] read straight from its fields (_size, _items at measured offsets): LdListCnt dst list offSize;
# LdList* dst list idx offItems offSize
LP = U + '.AddByteOffset(ref Boxes.Payload(o!), (System.IntPtr)ip[{0}])'
LOBJ = 'var o = refs[ip[2]]; if (o == null) VmHelpers.ThrowNull(s, (int)(ip - code)); '
add('LdListCnt', 3, '{ ' + LOBJ + '*(int*)(s + ip[1]) = ' + U + '.As<byte, int>(ref ' + LP.format(3) + '); }')
for n, t, ld in [('4', 'int[]', '*(int*)(s + ip[1]) = a[i];'), ('8', 'long[]', '*(long*)(s + ip[1]) = a[i];'), ('Ref', 'object?[]', 'refs[ip[1]] = a[i];')]:
    add('LdList' + n, 5, '{ ' + LOBJ + 'uint i = (uint)*(int*)(s + ip[3]); if (i >= (uint)' + U + '.As<byte, int>(ref ' + LP.format(5) + ')) VmHelpers.ThrowListIndex(s, (int)(ip - code)); '
        + 'var a = ' + U + '.As<' + t + '>(' + U + '.As<byte, object>(ref ' + LP.format(4) + ')); ' + ld + ' }')
# a[i] = b[j]: dstArr dstIdx srcArr srcIdx (load checked first, as LdElem then StElem)
for n, t_ in [('4', 'int[]'), ('8', 'long[]')]:
    add('CpElem' + n, 4, '{ var b = ' + U + '.As<' + t_ + '>(refs[ip[3]]); uint j = (uint)*(int*)(s + ip[4]); if (b == null || j >= (uint)b.Length) VmHelpers.ThrowIndex(b, s, (int)(ip - code)); '
        + 'var a = ' + U + '.As<' + t_ + '>(refs[ip[1]]); uint i = (uint)*(int*)(s + ip[2]); if (a == null || i >= (uint)a.Length) VmHelpers.ThrowIndex(a, s, (int)(ip - code)); a[i] = b[j]; }')
# a[i] += v, a[i] -= v (arr idx v), a[i] += x*y, a[i] -= x*y (arr idx x y): compound assignment to an element
for k, at in [('I32', 'int[]'), ('F32', 'float[]'), ('F64', 'double[]')]:
    tt = K[k]
    for nm, o in [('Add', '+'), ('Sub', '-')]:
        add(f'Elem{nm}{k}', 3, '{ ' + chk(at, 1) + f'a[i] {o}= {r(tt,3)}; }}')
        if k != 'I32':
            add(f'ElemMul{nm}{k}', 4, '{ ' + chk(at, 1) + f'a[i] {o}= {r(tt,3)} * {r(tt,4)}; }}')
# structs: ip[4] = element size
add('LdElemS', 4, '{ ' + chk('byte[]', 2) + U + '.CopyBlockUnaligned(ref *(s + ip[1]), ref ' + U + '.Add(ref a[0], (int)i * ip[4]), (uint)ip[4]); }')
add('StElemS', 4, '{ ' + chk('byte[]', 1) + U + '.CopyBlockUnaligned(ref ' + U + '.Add(ref a[0], (int)i * ip[4]), ref *(s + ip[3]), (uint)ip[4]); }')

# object: box / unbox (pool[ip[3]] is the value type), type tests, null branches
add('Box', 3, 'refs[ip[1]] = Interop.Read((System.Type)pool[ip[3]]!, s, refs, ip[2]);')
add('Unbox', 3, 'VmHelpers.Unbox(refs[ip[2]], (System.Type)pool[ip[3]]!, s, refs, ip[1]);')
add('IsInst', 3, '*(int*)(s + ip[1]) = ((System.Type)pool[ip[3]]!).IsInstanceOfType(refs[ip[2]]) ? 1 : 0;')
add('AsRef', 3, '{ var o = refs[ip[2]]; refs[ip[1]] = ((System.Type)pool[ip[3]]!).IsInstanceOfType(o) ? o : null; }')
add('JmpNull', 2, 'if (refs[ip[1]] == null) { ip = code + ip[2]; continue; }')
# JTypeEq obj classPool target: jump when obj is a script object of exactly that class (virtual calls)
add('JTypeEq', 3, '{ var o = ' + U + '.As<ScriptObject>(refs[ip[1]]); if (o != null && (object)o.Type == pool[ip[2]]) { ip = code + ip[3]; continue; } }')
add('JmpNotNull', 2, 'if (refs[ip[1]] != null) { ip = code + ip[2]; continue; }')
add('ToStrRef', 2, 'refs[ip[1]] = VmHelpers.ToStr(refs[ip[2]]);')

# small / unsigned integers share the int and long slots: only the operations whose bits differ get instructions
add('ToI8', 2, f'{r("int",1)} = (sbyte){r("int",2)};')
add('ToI16', 2, f'{r("int",1)} = (short){r("int",2)};')
for k, t in [('U32', 'uint'), ('U64', 'ulong')]:
    add('Div' + k, 3, f'{r(t,1)} = {r(t,2)} / {r(t,3)};')
    add('Rem' + k, 3, f'{r(t,1)} = {r(t,2)} % {r(t,3)};')
    add('Shr' + k, 3, f'{r(t,1)} = {r(t,2)} >> {r("int",3)};')
    add('Lt' + k, 3, f'{r("int",1)} = {r(t,2)} < {r(t,3)} ? 1 : 0;')
    add('Le' + k, 3, f'{r("int",1)} = {r(t,2)} <= {r(t,3)} ? 1 : 0;')
add('U32ToI64', 2, f'{r("long",1)} = {r("uint",2)};')
add('U32ToF32', 2, f'{r("float",1)} = {r("uint",2)};')
add('U32ToF64', 2, f'{r("double",1)} = {r("uint",2)};')
add('U64ToF32', 2, f'{r("float",1)} = {r("ulong",2)};')
add('U64ToF64', 2, f'{r("double",1)} = {r("ulong",2)};')
add('F32ToU64', 2, f'{r("ulong",1)} = (ulong){r("float",2)};')
add('F64ToU64', 2, f'{r("ulong",1)} = (ulong){r("double",2)};')
# the host's own cast (what a negative or too large value gives differs between runtimes: the script matches the C# around it)
add('F32ToU32', 2, f'{r("uint",1)} = (uint){r("float",2)};')
add('F64ToU32', 2, f'{r("uint",1)} = (uint){r("double",2)};')
add('ToStrU32', 2, f'refs[ip[1]] = ({r("uint",2)}).ToString();')
add('ToStrU64', 2, f'refs[ip[1]] = ({r("ulong",2)}).ToString();')
# one loop iteration of a script with a step limit (SlimScript.MaxSteps): operands are the limit and the loop's position
# structs that hold references and Nullable<T> live as boxes in reference slots (see Compiler.IsBoxed)
add('CloneBox', 2, 'refs[ip[1]] = System.Runtime.CompilerServices.RuntimeHelpers.GetObjectValue(refs[ip[2]]);')
add('LdElemBox', 3, 'refs[ip[1]] = ((System.Array)refs[ip[2]]!).GetValue(*(int*)(s + ip[3]));')
add('StElemBox', 3, '((System.Array)refs[ip[1]]!).SetValue(refs[ip[3]], *(int*)(s + ip[2]));')
add('IsNotNull', 2, '*(int*)(s + ip[1]) = refs[ip[2]] != null ? 1 : 0;')
add('Step', 2, 'if (--*(int*)(s - 16) < 0) VmHelpers.ThrowSteps(ip[1], ip[2]);')
add('Ext', 1, 'ip = VmExt.Run(ip, s, refs, pool); continue;')
# call of a delegate value: when it is a lambda of this frame, run its code here (no delegate invoke) and skip the
# regular call instruction that follows; otherwise fall through to it. Operands: skipTo deleg dstKind dst n (kind src)*n
add('CallL', 5, 'ip = VmHelpers.CallLambda(ip, s, refs, pool, code); continue;')
# call of a declared function (the callee is known when the script is compiled: no delegate, no check).
# Operands: info dstKind dst n (kind src)*n
add('CallF', 4, 'ip = VmHelpers.CallFunction(ip, s, refs, pool, code); continue;')
# end of a lambda's code: back to the caller recorded on the frame's call stack (CallL), or out of the VM when the lambda
# was invoked from outside (a delegate call from C#). The script itself ends with Ret, which stays a plain return.
# Fast call of a declared function (compiled as: JmpIf busy -> slow path; moves into the parameter slots; CallGo; move of the result).
# The frame's call stack is a block of int pairs (return offset, tag); its top pointer is kept just below the frame (s - 8).
# tag < 0: a fast call, -tag is the callee's busy slot. tag >= 0: VmHelpers.ReturnSlow (0: the lambda was invoked from
# outside the loop; else the index + 1 of a record with more to do: a recursive call, CallL / CallF).
add('CallGo', 2, '{ int** h = (int**)(s - 8); int* sp = *h; sp[0] = (int)(ip - code) + 3; sp[1] = -ip[2]; *h = sp + 2; *(int*)(s + ip[2]) = 1; ip = code + ip[1]; continue; }')
add('RetF', 0, '{ int** h = (int**)(s - 8); int* sp = *h - 2; *h = sp; int tag = sp[1]; if (tag >= 0) { ip = VmHelpers.ReturnSlow(tag, sp[0], s, refs, code); if (ip == null) return; continue; } *(int*)(s - tag) = 0; ip = code + sp[0]; continue; }')
# `Jmp x` where x holds RetF: the same return, same length as the Jmp (operand unused)
add('RetJ', 1, '{ int** h = (int**)(s - 8); int* sp = *h - 2; *h = sp; int tag = sp[1]; if (tag >= 0) { ip = VmHelpers.ReturnSlow(tag, sp[0], s, refs, code); if (ip == null) return; continue; } *(int*)(s - tag) = 0; ip = code + sp[0]; continue; }')
# loop back-edge with a step: v += step; if (v < limit) goto top   (step and limit: a slot or an immediate)
for name, o in [('Lt', '<'), ('Le', '<='), ('Gt', '>'), ('Ge', '>=')]:
    add(f'AddJ{name}I32', 4, f'if ((({r("int",1)}) += {r("int",2)}) {o} {r("int",3)}) {{ ip = code + ip[4]; continue; }}')
    add(f'AddJ{name}I32Imm', 4, f'if ((({r("int",1)}) += {r("int",2)}) {o} ip[3]) {{ ip = code + ip[4]; continue; }}')
    add(f'AddImmJ{name}I32', 4, f'if ((({r("int",1)}) += ip[2]) {o} {r("int",3)}) {{ ip = code + ip[4]; continue; }}')
    add(f'AddImmJ{name}I32Imm', 4, f'if ((({r("int",1)}) += ip[2]) {o} ip[3]) {{ ip = code + ip[4]; continue; }}')
# array elements at index + immediate (a[i + 1]): same order as the LdElem / StElem ops above (the compiler adds a fixed delta)
def chki(t, a): return f'var a = {U}.As<{t}>(refs[ip[{a}]]); uint i = (uint)(*(int*)(s + ip[{a + 1}]) + ip[4]); if (a == null || i >= (uint)a.Length) VmHelpers.ThrowIndex(a, s, (int)(ip - code)); '
for n, t, ld, st in [('4', 'int[]', '*(int*)(s + ip[1]) = a[i];', 'a[i] = *(int*)(s + ip[3]);'),
                     ('8', 'long[]', '*(long*)(s + ip[1]) = a[i];', 'a[i] = *(long*)(s + ip[3]);'),
                     ('U8', 'byte[]', '*(int*)(s + ip[1]) = a[i];', 'a[i] = (byte)*(int*)(s + ip[3]);'),
                     ('U16', 'ushort[]', '*(int*)(s + ip[1]) = a[i];', 'a[i] = (ushort)*(int*)(s + ip[3]);'),
                     ('Ref', 'object?[]', 'refs[ip[1]] = a[i];', 'a[i] = refs[ip[3]];')]:
    add('LdElem' + n + 'I', 4, '{ ' + chki(t, 2) + ld + ' }')
    add('StElem' + n + 'I', 4, '{ ' + chki(t, 1) + st + ' }')
# fields of an object, read and written in place (the offset is found once per field: SlimBindings.ClassFieldOffset)
FLD = 'var o = refs[ip[{0}]]; if (o == null) VmHelpers.ThrowNull(s, (int)(ip - code)); ref byte p = ref ' + U + '.AddByteOffset(ref Boxes.Payload(o!), (System.IntPtr)ip[{1}]); '
for n, ld, st in [('4', '*(int*)(s + ip[1]) = ' + U + '.As<byte, int>(ref p);', U + '.As<byte, int>(ref p) = *(int*)(s + ip[3]);'),
                  ('8', '*(long*)(s + ip[1]) = ' + U + '.As<byte, long>(ref p);', U + '.As<byte, long>(ref p) = *(long*)(s + ip[3]);'),
                  ('U8', '*(int*)(s + ip[1]) = p;', 'p = (byte)*(int*)(s + ip[3]);'),
                  ('U16', '*(int*)(s + ip[1]) = ' + U + '.As<byte, ushort>(ref p);', U + '.As<byte, ushort>(ref p) = (ushort)*(int*)(s + ip[3]);'),
                  ('Ref', 'refs[ip[1]] = ' + U + '.As<byte, object?>(ref p);', U + '.As<byte, object?>(ref p) = refs[ip[3]];')]:
    add('LdFld' + n, 3, '{ ' + FLD.format(2, 3) + ld + ' }')
    add('StFld' + n, 3, '{ ' + FLD.format(1, 2) + st + ' }')
add('LdFldS', 4, '{ ' + FLD.format(2, 3) + U + '.CopyBlockUnaligned(ref *(s + ip[1]), ref p, (uint)ip[4]); }')
add('StFldS', 4, '{ ' + FLD.format(1, 2) + U + '.CopyBlockUnaligned(ref p, ref *(s + ip[3]), (uint)ip[4]); }')
# host static fields in place (SlimBindings.StaticFieldAddress): LdSt* dst lo hi, StSt* lo hi src; the S forms take the
# byte count last
SA = '((byte*)((ulong)(uint)ip[{0}] | ((ulong)(uint)ip[{1}] << 32)))'
for n, ld, st in [('4', '*(int*)(s + ip[1]) = *(int*)' + SA.format(2, 3) + ';', '*(int*)' + SA.format(1, 2) + ' = *(int*)(s + ip[3]);'),
                  ('8', '*(long*)(s + ip[1]) = *(long*)' + SA.format(2, 3) + ';', '*(long*)' + SA.format(1, 2) + ' = *(long*)(s + ip[3]);'),
                  ('U8', '*(int*)(s + ip[1]) = *' + SA.format(2, 3) + ';', '*' + SA.format(1, 2) + ' = (byte)*(int*)(s + ip[3]);'),
                  ('U16', '*(int*)(s + ip[1]) = *(ushort*)' + SA.format(2, 3) + ';', '*(ushort*)' + SA.format(1, 2) + ' = (ushort)*(int*)(s + ip[3]);')]:
    add('LdSt' + n, 3, ld)
    add('StSt' + n, 3, st)
add('LdStRef', 3, 'refs[ip[1]] = ' + U + '.Read<object?>(' + SA.format(2, 3) + ');')
# a reference store through `ref object`: IL2CPP puts its write barrier there (Il2CppCodeGenWriteBarrier), as for StFldRef
add('StStRef', 3, U + '.AsRef<object?>(' + SA.format(1, 2) + ') = refs[ip[3]];')
add('LdStS', 4, U + '.CopyBlockUnaligned(s + ip[1], ' + SA.format(2, 3) + ', (uint)ip[4]);')
add('StStS', 4, U + '.CopyBlockUnaligned(' + SA.format(1, 2) + ', s + ip[3], (uint)ip[4]);')
# script classes (ScriptObject.cs): NewObj dst classPool; fields: value bytes at V[off], references at R[index]
add('NewObj', 2, 'refs[ip[1]] = ' + U + '.As<ScriptType>(pool[ip[2]])!.Alloc();')
# RenewS dst old classPool: a zero struct value in old's box (a recycled box, Compiler.Recycle), or a new one; old is cleared (taken once)
add('RenewS', 3, '{ var old = refs[ip[2]]; refs[ip[2]] = null; var st = ' + U + '.As<ScriptType>(pool[ip[3]])!; if (old is ScriptObject o && (object)o.Type == st && o.RX == null && o.VX == null && st.StructFields == null) { o.R0 = o.R1 = o.R2 = o.R3 = null; o.V0 = o.V1 = o.V2 = o.V3 = 0; refs[ip[1]] = o; } else refs[ip[1]] = st.Renew(old); }')
# script structs: CloneS dst src (a copy of the value; null stays null), FillS array classPool (new elements: zero boxes)
add('CloneS', 2, 'refs[ip[1]] = ' + U + '.As<ScriptObject>(refs[ip[2]])?.CloneStruct();')
add('FillS', 2, 'ScriptObject.FillStructs(refs[ip[1]], ' + U + '.As<ScriptType>(pool[ip[2]])!);')
OBJ = 'var o = ' + U + '.As<ScriptObject>(refs[ip[{0}]]); if (o == null) VmHelpers.ThrowNull(s, (int)(ip - code)); '
# inline fields (ScriptObject.R0..R3, V0..V3) are indexed from R0 / V0; the X variants (Ext) use the overflow arrays RX / VX
OBJX = 'var o = ' + U + '.As<ScriptObject>(refs[ip[{0}]]); if (o == null) VmHelpers.ThrowIndex(null); '  # (Ext: no code base for the error position)
IV = U + '.AddByteOffset(ref ' + U + '.As<long, byte>(ref o!.V0), (System.IntPtr)ip[{0}])'
IR = U + '.Add(ref ' + U + '.As<object?, RefSlot>(ref o!.R0), ip[{0}]).V'
add('LdOF4', 3, '{ ' + OBJ.format(2) + '*(int*)(s + ip[1]) = ' + U + '.As<byte, int>(ref ' + IV.format(3) + '); }')
# AddOF4 dst obj off x: dst = o.f + x (an inline int field)
add('AddOF4', 4, '{ ' + OBJ.format(2) + '*(int*)(s + ip[1]) = unchecked(' + U + '.As<byte, int>(ref ' + IV.format(3) + ') + *(int*)(s + ip[4])); }')
add('LdOF8', 3, '{ ' + OBJ.format(2) + '*(long*)(s + ip[1]) = ' + U + '.As<byte, long>(ref ' + IV.format(3) + '); }')
add('LdOFRef', 3, '{ ' + OBJ.format(2) + 'refs[ip[1]] = ' + IR.format(3) + '; }')
# LdOFElemU8 dst obj refField intField x: dst = o.A[o.O + x] (byte[] A and int O inline fields: FakePtr<byte>'s indexer)
add('LdOFElemU8', 5, '{ ' + OBJ.format(2) + 'var a = ' + U + '.As<byte[]>(' + IR.format(3) + '); uint i = (uint)unchecked(' + U + '.As<byte, int>(ref ' + IV.format(4) + ') + *(int*)(s + ip[5])); if (a == null || i >= (uint)a.Length) VmHelpers.ThrowIndex(a, s, (int)(ip - code)); *(int*)(s + ip[1]) = a[i]; }')
add('LdOFS', 4, '{ ' + OBJ.format(2) + U + '.CopyBlockUnaligned(ref *(s + ip[1]), ref ' + IV.format(3) + ', (uint)ip[4]); }')
add('StOF4', 3, '{ ' + OBJ.format(1) + U + '.As<byte, int>(ref ' + IV.format(2) + ') = *(int*)(s + ip[3]); }')
add('StOF8', 3, '{ ' + OBJ.format(1) + U + '.As<byte, long>(ref ' + IV.format(2) + ') = *(long*)(s + ip[3]); }')
add('StOFRef', 3, '{ ' + OBJ.format(1) + IR.format(2) + ' = refs[ip[3]]; }')
add('StOFS', 4, '{ ' + OBJ.format(1) + U + '.CopyBlockUnaligned(ref ' + IV.format(2) + ', ref *(s + ip[3]), (uint)ip[4]); }')
add('LdOF4X', 3, '{ ' + OBJX.format(2) + '*(int*)(s + ip[1]) = ' + U + '.As<byte, int>(ref o!.VX![ip[3]]); }')
add('LdOF8X', 3, '{ ' + OBJX.format(2) + '*(long*)(s + ip[1]) = ' + U + '.As<byte, long>(ref o!.VX![ip[3]]); }')
add('LdOFRefX', 3, '{ ' + OBJX.format(2) + 'refs[ip[1]] = o!.RX![ip[3]].V; }')
add('LdOFSX', 4, '{ ' + OBJX.format(2) + U + '.CopyBlockUnaligned(ref *(s + ip[1]), ref o!.VX![ip[3]], (uint)ip[4]); }')
add('StOF4X', 3, '{ ' + OBJX.format(1) + U + '.As<byte, int>(ref o!.VX![ip[2]]) = *(int*)(s + ip[3]); }')
add('StOF8X', 3, '{ ' + OBJX.format(1) + U + '.As<byte, long>(ref o!.VX![ip[2]]) = *(long*)(s + ip[3]); }')
add('StOFRefX', 3, '{ ' + OBJX.format(1) + 'o!.RX![ip[2]].V = refs[ip[3]]; }')
add('StOFSX', 4, '{ ' + OBJX.format(1) + U + '.CopyBlockUnaligned(ref o!.VX![ip[2]], ref *(s + ip[3]), (uint)ip[4]); }')
# a script class method's delegate (made by MkLambda) into its ScriptType: class index delegateSlot
add('ClsMethod', 3, 'VmHelpers.SetMethod(pool[ip[1]], ip[2], refs[ip[3]]);')
# 12-byte structs (Vector3): one instruction instead of a block copy
add('Mov12', 2, '{ byte* d = s + ip[1], a = s + ip[2]; *(long*)d = *(long*)a; *(int*)(d + 8) = *(int*)(a + 8); }')
add('Mov12x2', 4, '{ byte* d0 = s + ip[1], a0 = s + ip[2], d1 = s + ip[3], a1 = s + ip[4]; *(long*)d0 = *(long*)a0; *(int*)(d0 + 8) = *(int*)(a0 + 8); *(long*)d1 = *(long*)a1; *(int*)(d1 + 8) = *(int*)(a1 + 8); }')
# foreach over IEnumerable<T> (CompilerArrays.ForeachEnumerator): MoveNext through the interface, Current through a typed
# reader (EnumReader<T>, no boxing) instead of a reflection call per element (struct enumerators that hold references)
# EnumAdapter (pool): the collection's own struct enumerator (Dictionary<K,V>.Enumerator, kept boxed, called in place) or IEnumerator<T>
add('EnumBegin', 3, 'refs[ip[1]] = ' + U + '.As<EnumAdapter>(pool[ip[3]])!.Begin(refs[ip[2]]!);')
add('EnumMove', 3, 'if (!' + U + '.As<EnumAdapter>(pool[ip[2]])!.Move(refs[ip[1]]!)) { ip = code + ip[3]; continue; }')
add('EnumMoveJ', 3, 'if (' + U + '.As<EnumAdapter>(pool[ip[2]])!.Move(refs[ip[1]]!)) { ip = code + ip[3]; continue; }')
add('EnumCur', 3, U + '.As<EnumAdapter>(pool[ip[3]])!.Read(refs[ip[2]]!, s, refs, ip[1]);')
# the slot is cleared: the adapter may hand the box to the next loop (StructEnum), a second End must not see it
add('EnumEnd', 2, U + '.As<EnumAdapter>(pool[ip[2]])!.End(refs[ip[1]]); refs[ip[1]] = null;')
# function call result: Mov dst result; Jmp end (the fast path of EmitFuncCall)
add('MovJmp4', 3, '*(int*)(s + ip[1]) = *(int*)(s + ip[2]); ip = code + ip[3]; continue;')
add('MovJmp', 3, '*(long*)(s + ip[1]) = *(long*)(s + ip[2]); ip = code + ip[3]; continue;')
add('MovJmp12', 3, '{ byte* d = s + ip[1], a = s + ip[2]; *(long*)d = *(long*)a; *(int*)(d + 8) = *(int*)(a + 8); ip = code + ip[3]; continue; }')
add('MovJmpRef', 3, 'refs[ip[1]] = refs[ip[2]]; ip = code + ip[3]; continue;')
# a*b + c, a*b - c, c - a*b (no FMA: two roundings, as C#): dst a b c
for k in ['F32', 'F64']:
    t_ = K[k]
    add('MulAdd' + k, 4, f'{r(t_,1)} = {r(t_,2)} * {r(t_,3)} + {r(t_,4)};')
    add('MulSub' + k, 4, f'{r(t_,1)} = {r(t_,2)} * {r(t_,3)} - {r(t_,4)};')
    add('SubMul' + k, 4, f'{r(t_,1)} = {r(t_,4)} - {r(t_,2)} * {r(t_,3)};')
# a*b + c on int / uint (wraps like unchecked C#): LCGs, hashes
add('MulAddI32', 4, f"{r('int',1)} = unchecked({r('int',2)} * {r('int',3)} + {r('int',4)});")
# strings: s[i] and s.Length without a call
add('LdChar', 3, '{ var str = ' + U + '.As<string>(refs[ip[2]]); uint i = (uint)*(int*)(s + ip[3]); if (str == null || i >= (uint)str.Length) VmHelpers.ThrowIndex(str, s, (int)(ip - code)); *(int*)(s + ip[1]) = str[(int)i]; }')
add('StrLen', 2, '{ var str = ' + U + '.As<string>(refs[ip[2]]); if (str == null) VmHelpers.ThrowIndex(str, s, (int)(ip - code)); *(int*)(s + ip[1]) = str.Length; }')

# AddI64 + J{Lt,Le}I64 loop back-edge (as AddJ..I32 above) for a long loop variable (for (long j = ...; j <= n; j += i)): step and limit are long slots
for name, o in [('Lt', '<'), ('Le', '<=')]:
    add(f'AddJ{name}I64', 4, f'if ((({r("long",1)}) += {r("long",2)}) {o} {r("long",3)}) {{ ip = code + ip[4]; continue; }}')
# a[i] - b[j] on double arrays (NBody: dx = x[i] - x[j]): the left element is checked first, as two LdElem8 would
add('SubElemF64', 5, '{ var a = ' + U + '.As<double[]>(refs[ip[2]]); uint i = (uint)*(int*)(s + ip[3]); if (a == null || i >= (uint)a.Length) VmHelpers.ThrowIndex(a, s, (int)(ip - code)); '
    'var b = ' + U + '.As<double[]>(refs[ip[4]]); uint j = (uint)*(int*)(s + ip[5]); if (b == null || j >= (uint)b.Length) VmHelpers.ThrowIndex(b, s, (int)(ip - code)); '
    '*(double*)(s + ip[1]) = a[i] - b[j]; }')
# closures with C#'s captures (Compiler.EnvScope): a scope instance's captured variables (an Env, open while they are the
# frame's slots) are closed when the scope starts again (envSlot); MkClosure: dst info cache, the delegate bound to the Envs
add('EnvClose', 1, 'VmHelpers.EnvClose(s, refs, ip[1]);')
add('MkClosure', 3, 'VmHelpers.MkClosure(s, refs, pool, ip[1], ip[2], ip[3]);')
# a function / lambda body starts: the Envs of all its scopes (its loops' too: a return from inside a loop left them open)
add('EnvCloseFn', 1, 'VmHelpers.EnvCloseFn(s, refs, pool, ip[1]);')
# iterators (yield, Compiler.Iterators): a call makes the iterator (dst info itSlot: the function's region copied into it);
# MoveNext runs the body from where it stopped; `IterYield it value resume` (then RetF) hands a value out, IterEnd: no more
add('MkIter', 3, 'VmHelpers.MkIter(s, refs, pool, ip[1], ip[2], ip[3]);')
add('IterYield', 3, 'VmHelpers.IterYield(s, refs, ip[1], ip[2], ip[3]);')
add('IterEnd', 1, 'VmHelpers.IterEnd(refs, ip[1]);')
# async functions (await, Compiler.Async): the call makes the state and runs the body to its first stop (dst info it cont: dst
# gets the Task, -1 for async void); `AsyncAwait it resume` (then RetF) stops at an await; `AsyncDone it value` (-1: none)
add('MkAsync', 4, 'VmHelpers.MkAsync(s, refs, pool, ip[1], ip[2], ip[3], ip[4]);')
add('AsyncAwait', 2, 'VmHelpers.AsyncAwait(refs, ip[1], ip[2]);')
add('AsyncDone', 2, 'VmHelpers.AsyncDone(s, refs, ip[1], ip[2]);')
# an await in a function whose return type has an AsyncMethodBuilder: `AsyncAwaitB it awaiter site resume` (then RetF)
add('AsyncAwaitB', 4, 'VmHelpers.AsyncAwaitB(refs, pool, ip[1], ip[2], ip[3], ip[4]);')
# `checked`: + - * that throw OverflowException (Compiler: BinaryExpr.Checked), -x, and numeric conversions
# (`ChkConv dst src code`: code = from TypeCode * 32 + to TypeCode)
for k, t in [('I32', 'int'), ('I64', 'long'), ('U32', 'uint'), ('U64', 'ulong')]:
    for name, o in [('Add', '+'), ('Sub', '-'), ('Mul', '*')]:
        add('Chk' + name + k, 3, f'{r(t,1)} = checked({r(t,2)} {o} {r(t,3)});')
add('ChkNegI32', 2, f'{r("int",1)} = checked(-{r("int",2)});')
add('ChkNegI64', 2, f'{r("long",1)} = checked(-{r("long",2)});')
add('ChkConv', 3, 'VmHelpers.ChkConv(s, ip[1], ip[2], ip[3]);')
ext = [o for o in ops if o[0] in EXT]
ops = [o for o in ops if o[0] not in EXT]
assert len(ext) == len(EXT), EXT - {o[0] for o in ext}

# ---- light host->lambda path (Compiler.HostTier, docs/PERF_NOTES.md) ----
# An allow-list: an instruction not listed here is 0 (a lambda that contains it takes the general path).
# PURE: never runs user code (no property / operator / ToString / static ctor / callback), and no VM-level call
#       or exception-handling state. Throwing is fine (the light path keeps no state to unwind).
# HOST: may run host code, which may call the lambda again (the light path then still checks Busy).
# Mark a new instruction here only after checking its body (and the helper it calls).
PURE_FAMILIES = re.compile(r'^(Add|Sub|Mul|Div|Rem|Neg|Lt|Le|Gt|Ge|Eq|Ne|And|Or|Xor|Shl|Shr|Not)(I32|I64|F32|F64|U32|U64|B)(Imm)?$'
                           r'|^(Inc)?J(Lt|Le|Gt|Ge|Eq|Ne)I32(Imm)?$|^J(Lt|Le|Gt|Ge|Eq|Ne)I64$|^Add(Imm)?J(Lt|Le|Gt|Ge)I32(Imm)?$|^AddJ(Lt|Le)I64$'
                           r'|^(I32|I64|F32|F64|U32|U64)To(I32|I64|F32|F64|U32|U64)$'
                           r'|^(Ld|St)(Elem|Fld)(4|8|U8|U16|Ref|S)I?$')
PURE = {'LdOF4X', 'LdOF8X', 'LdOFRefX', 'LdOFSX', 'StOF4X', 'StOF8X', 'StOFRefX', 'StOFSX', 'NewObj', 'RenewS', 'LdOF4', 'AddOF4', 'LdOF8', 'LdOFRef', 'LdOFElemU8', 'LdOFS', 'StOF4', 'StOF8', 'StOFRef', 'StOFS', 'ElemAddI32', 'ElemSubI32', 'ElemAddF32', 'ElemSubF32', 'ElemMulAddF32', 'ElemMulSubF32', 'ElemAddF64', 'ElemSubF64', 'ElemMulAddF64', 'ElemMulSubF64', 'SubElemF64', 'Mov12x2', 'CpElem4', 'CpElem8', 'MovJmp4', 'MovJmp', 'MovJmp12', 'MovJmpRef', 'MulAddI32', 'MulAddF32', 'MulSubF32', 'SubMulF32', 'MulAddF64', 'MulSubF64', 'SubMulF64', 'Jmp', 'JmpIf', 'JmpIfNot', 'JmpNull', 'JmpNotNull', 'IncI32',
        'Mov', 'Mov2', 'Mov4', 'Mov4x2', 'Mov12', 'MovBytes', 'MovRef', 'Const', 'Const4', 'ConstRef', 'ZeroBytes',
        'LdU8', 'StU8', 'LdU16', 'StU16', 'LdAddr', 'RefToPtr', 'RecvPtr', 'ChkPtr', 'PtrToRef', 'RefEq', 'RefNe',
        'ToChar', 'ToI8', 'ToI16', 'Concat', 'StrEq', 'StrNe', 'LdChar', 'StrLen', 'ArrLen', 'NewArr', 'CastRef',
        'ToStrI32', 'ToStrI64', 'ToStrF32', 'ToStrF64', 'ToStrBool', 'ToStrChar', 'ToStrU32', 'ToStrU64',
        'IsInst', 'AsRef', 'IsNotNull', 'CloneBox'}
HOST = {'EnumBegin', 'EnumMove', 'EnumMoveJ', 'EnumCur', 'EnumEnd', 'CallW', 'CallD', 'CallR', 'Box', 'Unbox', 'ToStrRef', 'LdElemBox', 'StElemBox'}
NEVER = {'Ret', 'RetJ', 'MkLambda', 'EnvClose', 'MkClosure', 'EnvCloseFn', 'MkIter', 'IterYield', 'IterEnd', 'MkAsync', 'AsyncAwait', 'AsyncDone', 'AsyncAwaitB', 'CallL', 'CallF', 'CallGo', 'RetF', 'CallFin', 'RetFin', 'Throw', 'Rethrow', 'Step', 'Ext'}

def tier(n):
    if n in NEVER: return 0
    if n in PURE or PURE_FAMILIES.match(n): return 1
    if n in HOST: return 2
    return 0

# Operands that hold any int (immediates, native pointers, literal bits): the single-pass compile relocates every other
# operand by its value (Compiler.Relocate: slots are numbered per region, far above any code offset / size / pool index)
IMM_OP = re.compile(r'Imm|^LdSt|^StSt|^Const4?$|^CallW$|^(Ld|St)Elem\w*I$')
RAW = re.compile(r'(s \+ |refs\[|\(refs\)\[|pool\[|code \+ )?ip\[(\d+)\]')
def imm_mask(name, body):
    if not IMM_OP.search(name): return 0
    m = 0
    for x in RAW.finditer(body):
        if not x.group(1): m |= 1 << int(x.group(2))
    if name == 'CallW': m &= 0b110 # (ip[3]: the count)
    return m

def jump_at(body):
    m = re.search(r'ip = code \+ ip\[(\d)\]', body)
    return int(m.group(1)) if m else 0

H = '// <auto-generated> by tools/gen_vm.py. Do not edit. </auto-generated>\n#nullable enable\n'
with open(os.path.join(root, 'Op.g.cs'), 'w', newline='\n') as f:
    f.write(H + "#if !SLIMCS // shared with the runtime: a script compiler uses the host's\nnamespace SlimCs\n{\n    internal static class Op\n    {\n")
    for i, (n, c, _) in enumerate(ops):
        f.write(f'        public const int {n} = {i};\n')
    f.write('        // rare instructions: emitted as `Ext sub operands...`\n        public const int ExtBase = 1000;\n')
    for i, (n, c, _) in enumerate(ext):
        f.write(f'        public const int {n} = ExtBase + {i};\n')
    f.write('        public static readonly byte[] ExtArity = { ' + ', '.join(str(c) for _, c, _ in ext) + ' };\n')
    f.write('        public static readonly string[] ExtNames = { ' + ', '.join(f'"{n}"' for n, _, _ in ext) + ' };\n')
    f.write('        public static readonly byte[] Arity = { ' + ', '.join(str(c) for _, c, _ in ops) + ' };\n')
    f.write('        public static readonly string[] Names = { ' + ', '.join(f'"{n}"' for n, _, _ in ops) + ' };\n')
    f.write('        // what a lambda body may contain to get the light call path from C# (Compiler.HostTier): 1 pure, 2 may run host code, 0 neither\n')
    f.write('        public static readonly byte[] Tier = { ' + ', '.join(str(tier(n)) for n, _, _ in ops) + ' };\n')
    f.write('        public static readonly byte[] ExtTier = { ' + ', '.join(str(tier(n)) for n, _, _ in ext) + ' };\n')
    f.write('        // operands that are not slots or small numbers (bit i: operand i): Compiler.Relocate leaves them\n')
    f.write('        public static readonly byte[] Imm = { ' + ', '.join(str(imm_mask(n, b)) for n, _, b in ops) + ' };\n')
    f.write('        public static readonly byte[] ExtImm = { ' + ', '.join(str(imm_mask(n, b)) for n, _, b in ext) + ' };\n')
    f.write('        // operand index of the jump target (absolute code offset), 0: not a jump\n')
    f.write('        public static readonly byte[] JumpAt = { ' + ', '.join(str(jump_at(b)) for _, _, b in ops) + ' };\n')
    f.write('    }\n}\n#endif\n')
EH_ONLY = {'CallFin', 'RetFin', 'Throw', 'Rethrow'}  # only programs with `try` emit them, and those run on ExecEh

# (HOST: they run host code, which may throw; one int store next to a call through an interface)
POS = {'Ext', 'CallW', 'CallD', 'CallR', 'CallL', 'CallF', 'CastRef', 'NewArr', 'Throw'} | HOST

def cases(indent, eh):
    out = []
    for n, c, body in ops:
        if n in EH_ONLY and not eh:
            continue  # keep the plain loop exactly as it was: extra cases cost the hot switch (IL2CPP/MSVC, measured)
        tail = f' ip += {c + 1}; continue;' if not body.startswith('return') and not body.startswith('ip = ') and not body.endswith('continue;') and not (body.startswith('{') and body.endswith('continue; }')) else ''
        # instructions that can fail leave their offset in the frame header: an error is reported at that position.
        # (Reading ip in the catch instead made the compiler keep ip in memory around every call: 20% slower interop on IL2CPP.)
        pos = '*(int*)(s - 24) = (int)(ip - code); ' if n in POS or ((n.startswith('Div') or n.startswith('Rem')) and 'I' in n) else ''
        out.append(f'{indent}case Op.{n}: {pos}{body}{tail}\n')
    out.append(f'{indent}default: VmHelpers.BadOpcode(*ip); return;\n')
    return ''.join(out)
with open(os.path.join(root, 'Vm.g.cs'), 'w', newline='\n') as f:
    f.write(H + '''#if !SLIMCS // the VM runtime: not read by SlimCs itself (a script compiler uses the host's)
using Unity.IL2CPP.CompilerServices;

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
#if SLIMCS_PROF
                    Prof.Hit(*ip); if (Prof.Allocates(*ip)) Prof.Site(*ip * 1000000 + (int)(ip - code)); else if (*ip == Op.CallGo) Prof.Call(ip[1]); if (*ip == Op.CallD || *ip == Op.CallR) Prof.Obj(pool[ip[1]]); else if (*ip == Op.CallW) Prof.Fn(ip[1], ip[2]);
#endif
                    switch (*ip)
                    {
''' + cases('                        ', False) + '''                    }
                }
            }
            // (the try also changes MSVC's code layout of the loop: faster on IL2CPP, measured)
            catch (System.Exception) { throw; }
        }

        /// <summary>Same VM with try/catch around the dispatch loop: only programs that contain `try` use it.</summary>
        [Il2CppSetOption(Option.NullChecks, false)]
        [Il2CppSetOption(Option.ArrayBoundsChecks, false)]
        public static void ExecEh(int* code, byte* s, object?[] refs, object?[] pool, int entry, EhEntry[] eh, int owner = -1)
        {
            int* ip = code + entry;
            if (owner < 0) owner = entry; // the body whose handlers apply (a stopped iterator / async function goes on mid-body: ScriptCo)
            int baseH = System.Runtime.CompilerServices.Unsafe.As<Frame>(refs[refs.Length - 1]!).StackOffset; // calls made in this loop sit above
            while (true)
            {
                try
                {
                    while (true)
                    {
#if SLIMCS_PROF
                        Prof.Hit(*ip); if (Prof.Allocates(*ip)) Prof.Site(*ip * 1000000 + (int)(ip - code)); else if (*ip == Op.CallGo) Prof.Call(ip[1]); if (*ip == Op.CallD || *ip == Op.CallR) Prof.Obj(pool[ip[1]]); else if (*ip == Op.CallW) Prof.Fn(ip[1], ip[2]);
#endif
                        switch (*ip)
                        {
''' + cases('                            ', True) + '''                        }
                    }
                }
                catch (System.Exception ex)
                {
                    int at = (int)(ip - code);
                    int h = VmHelpers.HandleEh(eh, owner, at, ex, refs, pool, baseH);
                    if (h < 0) { *(int*)(s - 24) = at; throw; }
                    ip = code + h;
                }
            }
        }
    }

    /// <summary>Rare instructions (`Ext sub operands...`), kept out of the hot switch. Returns the next instruction.</summary>
    internal static unsafe class VmExt
    {
        [Il2CppSetOption(Option.NullChecks, false)]
        [Il2CppSetOption(Option.ArrayBoundsChecks, false)]
        public static int* Run(int* ip, byte* s, object?[] refs, object?[] pool)
        {
            ip++; // *ip is the sub-opcode; operands are ip[1..] as in the main loop
            switch (*ip)
            {
''' + ''.join(f'                case {i}: {body} return ip + {c + 1};\n' for i, (n, c, body) in enumerate(ext)) + '''                default: VmHelpers.BadOpcode(1000 + *ip); return ip;
            }
        }
    }
}
#endif
''')
print(len(ops), 'ops +', len(ext), 'ext')
