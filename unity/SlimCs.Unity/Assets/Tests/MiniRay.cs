// miniray (https://github.com/ericsink/wasm2cil/blob/master/miniray/miniray.c, a tiny SDF ray marcher) in C#.
// MiniRay.Native is a direct translation (float math, System.Numerics.Vector3), and MiniRay.Script is the same program
// as a SlimCs script (local functions; the globals are captured variables). Both render every `step`-th pixel of the
// 600x220 image and return a checksum of the pixels.
// The same file is used by bench/SlimCs.Benchmarks and unity/SlimCs.Unity/Assets/Tests: keep the copies equal.
using System;
using System.Numerics;

namespace SlimCs.Workloads
{
    public static class MiniRay
    {
        public const string Script = @"using System;
using System.Numerics;
float H = .5f, Z = .33f, Y = .66f, I = 0;
Vector3 L = new Vector3(0, 0, 0), W = new Vector3(1, 1, 1), F = L, P = L, C = L, M = L, N = L;
string B = ""BCJB@bJBHbJCE[FLL_A[FLMCA[CCTT`T"";

Vector3 G(float x, float y, float z) => new Vector3(x, y, z);
Vector3 A(Vector3 a, Vector3 b, float c) => new Vector3(a.X + b.X * c, a.Y + b.Y * c, a.Z + b.Z * c);
float O(Vector3 a, Vector3 b) => a.X * b.X + a.Y * b.Y + a.Z * b.Z;
Vector3 S(Vector3 a, float s) => new Vector3(a.X * s, a.Y * s, a.Z * s);
Vector3 Nrm(Vector3 a) => S(a, 1 / MathF.Sqrt(O(a, a)));
float U(float a) => a < 0 ? 0 : a > 1 ? 1 : a;

float Q(Vector3 c, Vector3 m)
{
    var dd = A(P, c, -1);
    float d = O(dd, dd);
    if (d < I) { C = c; M = m; I = d; }
    return d;
}

float D(Vector3 p)
{
    float x = 0;
    I = 99;
    P = p;
    for (int b = 0; b < B.Length; b += 2)
    {
        int c0 = B[b], c1 = B[b + 1];
        x += c0 / 4 & 15;
        int o = c0 & 3, a = c1 & 7, y = c1 / 8 & 7;
        var k = G(x, y, 0);
        var d = G(a * (o & 1), o / 2 * a, 0);
        if (o != 0) Q(A(k, d, U(O(A(p, k, -1), d) / O(d, d))), F);
        else
        {
            float r = H * (a & 1) + 1, t = MathF.Atan2(p.Y - y * H, p.X - x * H), l = -MathF.PI * (a / 4 & 1), u = MathF.PI * (a / 2 & 1);
            t = t < l ? l : t > u ? u : t;
            Q(A(S(k, H), G(MathF.Cos(t), MathF.Sin(t), 0), r), F);
        }
    }
    N = G(0, 1, 0);
    Q(A(p, N, -O(p, N) - .9f), W);
    if (M.X == 1 && ((((int)((p.X + 64) / 8)) ^ ((int)((p.Z + 64) / 8))) & 1) != 0) M = G(Y, 0, 0);
    N = A(P, C, -1);
    return MathF.Sqrt(I) - .45f;
}

Vector3 R(Vector3 o, Vector3 d, float z)
{
    float u = 0, l = 0, i = 0, a = 1, k = d.Z * d.Z;
    while (u < 97)
    {
        u += l;
        var p = A(o, d, u);
        l = D(p);
        if (l * l < .001f)
        {
            p = M;
            var n = Nrm(N);
            o = A(o, d, u);
            while (++i < 6) a -= U(i / 5 - D(A(o, n, i / 5))) / MathF.Pow(2, i);
            p = S(p, (U(O(n, L)) * Z + Y) * a);
            if (z != 0) p = A(S(p, Y), R(A(o, n, .1f), A(d, n, -2 * O(d, n)), z - 1), Z);
            u = MathF.Pow(U(O(n, Nrm(A(L, d, -1)))), 40);
            return A(S(p, 1 - u), W, u);
        }
    }
    return G(k, k, 1);
}

L = Nrm(G(-1, 1, 2));
F = G(Y, Y, 1);
long sum = 0;
for (int py = -110; py < 110; py += step)
    for (int px = -300; px < 300; px += step)
    {
        var c = S(R(G(-2, 4, 25), Nrm(A(G(10.25f, -2, -25), A(S(Nrm(G(5, 0, 2)), px), Nrm(G(-2, 73, 0)), -py), .034f)), 2), 255);
        sum += ((int)c.X & 255) + ((int)c.Y & 255) * 7 + ((int)c.Z & 255) * 13;
    }
return sum;
";

        static float H = .5f, Z = .33f, Y = .66f, I;
        static Vector3 L, W = new Vector3(1, 1, 1), F, P, C, M, N;
        const string B = "BCJB@bJBHbJCE[FLL_A[FLMCA[CCTT`T";

        static Vector3 G(float x, float y, float z) => new Vector3(x, y, z);
        static Vector3 A(Vector3 a, Vector3 b, float c) => new Vector3(a.X + b.X * c, a.Y + b.Y * c, a.Z + b.Z * c);
        static float O(Vector3 a, Vector3 b) => a.X * b.X + a.Y * b.Y + a.Z * b.Z;
        static Vector3 S(Vector3 a, float s) => new Vector3(a.X * s, a.Y * s, a.Z * s);
        static Vector3 Nrm(Vector3 a) => S(a, 1 / MathF.Sqrt(O(a, a)));
        static float U(float a) => a < 0 ? 0 : a > 1 ? 1 : a;

        static float Q(Vector3 c, Vector3 m)
        {
            var dd = A(P, c, -1);
            float d = O(dd, dd);
            if (d < I) { C = c; M = m; I = d; }
            return d;
        }

        static float D(Vector3 p)
        {
            float x = 0;
            I = 99;
            P = p;
            for (int b = 0; b < B.Length; b += 2)
            {
                int c0 = B[b], c1 = B[b + 1];
                x += c0 / 4 & 15;
                int o = c0 & 3, a = c1 & 7, y = c1 / 8 & 7;
                var k = G(x, y, 0);
                var d = G(a * (o & 1), o / 2 * a, 0);
                if (o != 0) Q(A(k, d, U(O(A(p, k, -1), d) / O(d, d))), F);
                else
                {
                    float r = H * (a & 1) + 1, t = MathF.Atan2(p.Y - y * H, p.X - x * H), l = -MathF.PI * (a / 4 & 1), u = MathF.PI * (a / 2 & 1);
                    t = t < l ? l : t > u ? u : t;
                    Q(A(S(k, H), G(MathF.Cos(t), MathF.Sin(t), 0), r), F);
                }
            }
            N = G(0, 1, 0);
            Q(A(p, N, -O(p, N) - .9f), W);
            if (M.X == 1 && ((((int)((p.X + 64) / 8)) ^ ((int)((p.Z + 64) / 8))) & 1) != 0) M = G(Y, 0, 0);
            N = A(P, C, -1);
            return MathF.Sqrt(I) - .45f;
        }

        static Vector3 R(Vector3 o, Vector3 d, float z)
        {
            float u = 0, l = 0, i = 0, a = 1, k = d.Z * d.Z;
            while (u < 97)
            {
                u += l;
                var p = A(o, d, u);
                l = D(p);
                if (l * l < .001f)
                {
                    p = M;
                    var n = Nrm(N);
                    o = A(o, d, u);
                    while (++i < 6) a -= U(i / 5 - D(A(o, n, i / 5))) / MathF.Pow(2, i);
                    p = S(p, (U(O(n, L)) * Z + Y) * a);
                    if (z != 0) p = A(S(p, Y), R(A(o, n, .1f), A(d, n, -2 * O(d, n)), z - 1), Z);
                    u = MathF.Pow(U(O(n, Nrm(A(L, d, -1)))), 40);
                    return A(S(p, 1 - u), W, u);
                }
            }
            return G(k, k, 1);
        }

        public static long Native(int step)
        {
            L = Nrm(G(-1, 1, 2));
            F = G(Y, Y, 1);
            long sum = 0;
            for (int py = -110; py < 110; py += step)
                for (int px = -300; px < 300; px += step)
                {
                    var c = S(R(G(-2, 4, 25), Nrm(A(G(10.25f, -2, -25), A(S(Nrm(G(5, 0, 2)), px), Nrm(G(-2, 73, 0)), -py), .034f)), 2), 255);
                    sum += ((int)c.X & 255) + ((int)c.Y & 255) * 7 + ((int)c.Z & 255) * 13;
                }
            return sum;
        }
    }
}
