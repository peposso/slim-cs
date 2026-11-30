# Writes the base64 of a tiny hand-assembled wasm module for the engine comparison (Loop / Fib / Float / Call):
#   loop(n: i32) -> i32: s += i & 7 for i < n;  fib(n: i32) -> i32: a, b = b, a + b n times;  g(x: f32) -> f32: x * x + 1
#   flt(n: i32) -> f64: s += 1.0 / (x * x) for x = 1..n
# No toolchain needed. Prints two lines (this module, then the long one below) for unity/SlimCs.Unity/Assets/Tests/SmallWasm.cs.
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
I32, F32, F64 = 0x7F, 0x7D, 0x7C
def ftype(p, r): return b'\x60' + vec([bytes([p])]) + vec([bytes([r])])
types = vec([ftype(I32, I32), ftype(F32, F32), ftype(I32, F64)])
funcs = vec([uleb(0), uleb(0), uleb(1), uleb(2)])
exports = vec([name('loop') + b'\x00' + uleb(0), name('fib') + b'\x00' + uleb(1), name('g') + b'\x00' + uleb(2),
               name('flt') + b'\x00' + uleb(3)])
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
# flt: n=0, i=1 (i32), s=2, x=3 (f64); i32.gt_s, f64.convert_i32_s, f64.mul / div / add
flt = (c32(1) + set_(1) + b'\x02\x40\x03\x40' + get(1) + get(0) + b'\x4a\x0d\x01'
       + get(1) + b'\xb7' + set_(3) + get(2) + b'\x44' + struct.pack('<d', 1.0) + get(3) + get(3) + b'\xa2\xa3\xa0' + set_(2)
       + get(1) + c32(1) + b'\x6a' + set_(1) + b'\x0c\x00\x0b\x0b' + get(2) + b'\x0b')
def body(local_groups, code):
    b = vec([uleb(n) + bytes([t]) for n, t in local_groups]) + code
    return uleb(len(b)) + b
code = vec([body([(2, I32)], loop), body([(4, I32)], fib), body([], g), body([(1, I32), (2, F64)], flt)])
wasm = b'\x00asm\x01\x00\x00\x00' + section(1, types) + section(3, funcs) + section(7, exports) + section(10, code)
print(base64.b64encode(wasm).decode())

# The long module of the compile-time comparison: LONG functions like fib, f_k(n) = fib(n) + f_{k-1}(n) (Engines.cs LongCount).
LONG = 25
def fib_calling(k):
    tail = get(1) + ((get(0) + b'\x10' + uleb(k - 1) + b'\x6a') if k > 0 else b'') + b'\x0b'
    return fib[:-len(get(1) + b'\x0b')] + tail
long_code = vec([body([(4, I32)], fib_calling(k)) for k in range(LONG)])
long_wasm = (b'\x00asm\x01\x00\x00\x00' + section(1, vec([ftype(I32, I32)])) + section(3, vec([uleb(0)] * LONG))
             + section(7, vec([name('f') + b'\x00' + uleb(LONG - 1)])) + section(10, long_code))
print(base64.b64encode(long_wasm).decode())
