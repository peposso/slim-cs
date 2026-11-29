"""Where the VM's hot switch cases landed in the machine code (compare two IL2CPP players; docs/PERF_NOTES.md).

  python tools/check_vm_layout.py <player> a.asm          # writes the Vm.Exec disassembly
  python tools/vm_case_layout.py a.asm <player>/GameAssembly.dll src/SlimCs/Op.g.cs LdElem4,AddI32Imm,...

Per op: offset of its case from the function start, size, instruction count, and offset within a 64-byte line.
Reads the dispatch jump table (`movl 0x...(%rdx,%rax,4)` relative to the image base) from the DLL file.
"""
import re,subprocess,sys,struct
asmf,dll,opg=sys.argv[1:4]; names=sys.argv[4].split(',')
asm=open(asmf).read().splitlines()
lines=[(int(l.split(':')[0],16),l.split('\t',1)[-1].strip()) for l in asm if re.match(r'^[0-9a-f]+:',l)]
disp=[l for l in asm if 'movl\t0x' in l and '(%rdx,%rax,4)' in l][0]
tab=int(re.search(r'0x([0-9a-f]+)\(%rdx',disp).group(1),16); n=int(re.findall(r'cmpl\t\$0x([0-9a-f]+), %eax',open(asmf).read())[0],16)+1
base=0x180000000
d=open(dll,'rb').read(); pe=struct.unpack_from('<I',d,0x3c)[0]; ns=struct.unpack_from('<H',d,pe+6)[0]; oh=struct.unpack_from('<H',d,pe+20)[0]
for k in range(ns):
    o=pe+24+oh+40*k; vs,va,rs,rp=struct.unpack_from('<IIII',d,o+8,)
    if va<=tab<va+vs: fo=tab-va+rp
ents=[base+v for v in struct.unpack_from(f'<{n}I',d,fo)]
ops={m.group(1):int(m.group(2)) for m in re.finditer(r'const int (\w+) = (\d+);',open(opg).read())}
starts=sorted(set(ents)); addrs=[a for a,_ in lines]
import bisect
for nm in names:
    a=ents[ops[nm]]; nx=starts[bisect.bisect_right(starts,a)] if bisect.bisect_right(starts,a)<len(starts) else a
    i=bisect.bisect_left(addrs,a); j=bisect.bisect_left(addrs,nx)
    print(f'{nm:12} +{a-addrs[0]:#07x} {nx-a:4}B {j-i:3} insns  line {a&63:2}(%64)')
