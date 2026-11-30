# Writes the base64 of a tiny hand-assembled wasm module for the engine comparison (Loop / Fib / Call):
#   loop(n: i32) -> i32: s += i & 7 for i < n;  fib(n: i32) -> i32: a, b = b, a + b n times;  g(x: f32) -> f32: x * x + 1
# No toolchain needed. Output goes into unity/SlimCs.Unity/Assets/Tests/SmallWasm.cs.
import base64, struct
def uleb(n):
    out = bytearray()
    while True:
        b = n & 0x7F; n >>= 7
        out.append(b | (0x80 if n else 0))
        if not n: return bytes(out)
def vec(items): return uleb(len(items)) + b''.join(items)
def section(id, body): return bytes([id]) + uleb(len(body)) + body
def name(s): return uleb(len(s)) + s.encode()
I32, F32 = 0x7F, 0x7D
types = vec([b'\x60' + vec([bytes([I32])]) + vec([bytes([I32])]), b'\x60' + vec([bytes([F32])]) + vec([bytes([F32])])])
funcs = vec([uleb(0), uleb(0), uleb(1)])
exports = vec([name('loop') + b'\x00' + uleb(0), name('fib') + b'\x00' + uleb(1), name('g') + b'\x00' + uleb(2)])
get = lambda i: b'\x20' + uleb(i)
set_ = lambda i: b'\x21' + uleb(i)
c32 = lambda v: b'\x41' + bytes([v])  # small non-negative constants only
# loop: n=0, s=1, i=2
loop = (b'\x02\x40\x03\x40' + get(2) + get(0) + b'\x4e\x0d\x01'
        + get(1) + get(2) + c32(7) + b'\x71\x6a' + set_(1)
        + get(2) + c32(1) + b'\x6a' + set_(2) + b'\x0c\x00\x0b\x0b' + get(1) + b'\x0b')
# fib: n=0, a=1, b=2, i=3, t=4
fib = (c32(1) + set_(2) + b'\x02\x40\x03\x40' + get(3) + get(0) + b'\x4e\x0d\x01'
       + get(1) + get(2) + b'\x6a' + set_(4) + get(2) + set_(1) + get(4) + set_(2)
       + get(3) + c32(1) + b'\x6a' + set_(3) + b'\x0c\x00\x0b\x0b' + get(1) + b'\x0b')
g = get(0) + get(0) + b'\x94' + b'\x43' + struct.pack('<f', 1.0) + b'\x92\x0b'
def body(locals_, code):
    b = (vec([uleb(locals_) + bytes([I32])]) if locals_ else vec([])) + code
    return uleb(len(b)) + b
code = vec([body(2, loop), body(4, fib), body(0, g)])
wasm = b'\x00asm\x01\x00\x00\x00' + section(1, types) + section(3, funcs) + section(7, exports) + section(10, code)
print(base64.b64encode(wasm).decode())
