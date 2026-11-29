"""Checks how MSVC laid out Vm.Exec's dispatch loop in an IL2CPP GameAssembly.dll (see docs/PERF_NOTES.md).

  python tools/check_vm_layout.py <player dir> [out.asm] [function prefix]

Good ("top"): the cases jump straight to the dispatch at the top of the function (1 jmp + 1 indirect per op).
Bad ("tail"): the cases jump to a block at the end that jumps back to the top (2 jmps per op, 10-25% slower).
Exit code: 0 good, 2 bad, 1 the check could not run (tools / pdb missing).
Needs llvm-pdbutil and llvm-objdump on PATH.
"""
import collections, os, re, subprocess, sys


def run(*a):
    return subprocess.run(a, capture_output=True, text=True, errors='replace').stdout


def main():
    player = sys.argv[1]
    out = sys.argv[2] if len(sys.argv) > 2 else None
    prefix = sys.argv[3] if len(sys.argv) > 3 else 'Vm_Exec_m'
    dll = os.path.join(player, 'GameAssembly.dll')
    pdb = os.path.join(player, 'test_BackUpThisFolder_ButDontShipItWithYourGame', 'GameAssembly.pdb')
    if not (os.path.exists(dll) and os.path.exists(pdb)):
        print('layout: GameAssembly.dll / .pdb not found'); return 1
    pub = run('llvm-pdbutil', 'dump', '--publics', pdb)
    m = re.search(r'`' + prefix + r'[0-9A-F]+(?:_gshared)?`\s*\n\s*flags = function, addr = (\d+):(\d+)', pub)
    if not m:
        print('layout: symbol not found (llvm-pdbutil missing?)'); return 1
    sec, off = int(m.group(1)), int(m.group(2))
    vmas = [int(x, 16) for x in re.findall(r'^\s*\d+ \S+\s+[0-9a-f]+ ([0-9a-f]+)', run('llvm-objdump', '-h', dll), re.M)]
    start = vmas[sec - 1] + off
    asm = run('llvm-objdump', '-d', '--no-show-raw-insn', f'--start-address={start:#x}', f'--stop-address={start + 200000:#x}', dll)
    lines = asm.splitlines()
    first = next(i for i, l in enumerate(lines) if re.match(r'\s*[0-9a-f]+:', l))
    end = next((i for i in range(first, len(lines)) if 'int3' in lines[i]), len(lines))
    body = lines[first:end]
    if out:
        with open(out, 'w', newline='\n') as f: f.write('\n'.join(body) + '\n')
    size = int(body[-1].split(':')[0], 16) - start
    targets = collections.Counter(int(t, 16) for t in re.findall(r'\sjmp\s+0x([0-9a-f]+)', '\n'.join(body)))
    if not targets:
        print('layout: no jumps found'); return 1
    hot, n = targets.most_common(1)[0]
    where = hot - start
    tail = where > size // 2
    print(f'layout: {"TAIL (slow, 2 jmps/op)" if tail else "top (good)"}  start {start:#x} (%64 = {start % 64}), hot jmp target +{where:#x} of {size:#x} bytes, {n} jumps'
          + (f' -> {out}' if out else ''))
    return 2 if tail else 0


if __name__ == '__main__':
    sys.exit(main())
