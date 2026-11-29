// Small classic programs as perf workloads: each has a native C# version and the same program as a SlimCs script,
// returning a checksum so both can be compared. Scripts take one int parameter `n` (the size).
// The same file is used by bench/SlimCs.Benchmarks and unity/SlimCs.Unity/Assets/Tests: keep the copies equal.
using System;

namespace SlimCs.Workloads
{
    /// <summary>fannkuch-redux (Benchmarks Game): flips of permutations. int arrays and branches only. Returns checksum * 1000 + max flips.</summary>
    public static class Fannkuch
    {
        public const string Script = @"
int[] perm = new int[n], perm1 = new int[n], count = new int[n];
int maxFlips = 0, checksum = 0, permCount = 0, r = n;
for (int i = 0; i < n; i++) perm1[i] = i;
while (true)
{
    while (r != 1) { count[r - 1] = r; r--; }
    for (int i = 0; i < n; i++) perm[i] = perm1[i];
    int flips = 0;
    int k = perm[0];
    while (k != 0)
    {
        int i = 0, j = k;
        while (i < j) { int t = perm[i]; perm[i] = perm[j]; perm[j] = t; i++; j--; }
        flips++;
        k = perm[0];
    }
    if (flips > maxFlips) maxFlips = flips;
    checksum += (permCount & 1) == 0 ? flips : -flips;
    while (true)
    {
        if (r == n) return (long)checksum * 1000 + maxFlips;
        int perm0 = perm1[0];
        for (int i = 0; i < r; i++) perm1[i] = perm1[i + 1];
        perm1[r] = perm0;
        count[r]--;
        if (count[r] > 0) break;
        r++;
    }
    permCount++;
}
return 0; // not reached (a script has to end with return)
";

        public static long Native(int n)
        {
            int[] perm = new int[n], perm1 = new int[n], count = new int[n];
            int maxFlips = 0, checksum = 0, permCount = 0, r = n;
            for (int i = 0; i < n; i++) perm1[i] = i;
            while (true)
            {
                while (r != 1) { count[r - 1] = r; r--; }
                for (int i = 0; i < n; i++) perm[i] = perm1[i];
                int flips = 0;
                int k = perm[0];
                while (k != 0)
                {
                    int i = 0, j = k;
                    while (i < j) { int t = perm[i]; perm[i] = perm[j]; perm[j] = t; i++; j--; }
                    flips++;
                    k = perm[0];
                }
                if (flips > maxFlips) maxFlips = flips;
                checksum += (permCount & 1) == 0 ? flips : -flips;
                while (true)
                {
                    if (r == n) return (long)checksum * 1000 + maxFlips;
                    int perm0 = perm1[0];
                    for (int i = 0; i < r; i++) perm1[i] = perm1[i + 1];
                    perm1[r] = perm0;
                    count[r]--;
                    if (count[r] > 0) break;
                    r++;
                }
                permCount++;
            }
        }
    }

    /// <summary>n-body (Benchmarks Game): the outer planets, `n` steps of 0.01. double arrays, Math.Sqrt. Returns the final energy.</summary>
    public static class NBody
    {
        public const string Script = @"
using System;
double PI = 3.141592653589793, SM = 4 * PI * PI, DPY = 365.24;
double[] x = new double[5], y = new double[5], z = new double[5], vx = new double[5], vy = new double[5], vz = new double[5], m = new double[5];
x[0] = 0; y[0] = 0; z[0] = 0;
vx[0] = 0 * DPY; vy[0] = 0 * DPY; vz[0] = 0 * DPY; m[0] = 1 * SM;
x[1] = 4.84143144246472090e+00; y[1] = -1.16032004402742839e+00; z[1] = -1.03622044471123109e-01;
vx[1] = 1.66007664274403694e-03 * DPY; vy[1] = 7.69901118419740425e-03 * DPY; vz[1] = -6.90460016972063023e-05 * DPY; m[1] = 9.54791938424326609e-04 * SM;
x[2] = 8.34336671824457987e+00; y[2] = 4.12479856412430479e+00; z[2] = -4.03523417114321381e-01;
vx[2] = -2.76742510726862411e-03 * DPY; vy[2] = 4.99852801234917238e-03 * DPY; vz[2] = 2.30417297573763929e-05 * DPY; m[2] = 2.85885980666130812e-04 * SM;
x[3] = 1.28943695621391310e+01; y[3] = -1.51111514016986312e+01; z[3] = -2.23307578892655734e-01;
vx[3] = 2.96460137564761618e-03 * DPY; vy[3] = 2.37847173959480950e-03 * DPY; vz[3] = -2.96589568540237556e-05 * DPY; m[3] = 4.36624404335156298e-05 * SM;
x[4] = 1.53796971148509165e+01; y[4] = -2.59193146099879641e+01; z[4] = 1.79258772950371181e-01;
vx[4] = 2.68067772490389322e-03 * DPY; vy[4] = 1.62824170038242295e-03 * DPY; vz[4] = -9.51592254519715870e-05 * DPY; m[4] = 5.15138902046611451e-05 * SM;
double px = 0, py = 0, pz = 0;
for (int i = 0; i < 5; i++) { px += vx[i] * m[i]; py += vy[i] * m[i]; pz += vz[i] * m[i]; }
vx[0] = -px / SM; vy[0] = -py / SM; vz[0] = -pz / SM;
double dt = 0.01;
for (int s = 0; s < n; s++)
{
    for (int i = 0; i < 5; i++)
        for (int j = i + 1; j < 5; j++)
        {
            double dx = x[i] - x[j], dy = y[i] - y[j], dz = z[i] - z[j];
            double d2 = dx * dx + dy * dy + dz * dz;
            double mag = dt / (d2 * Math.Sqrt(d2));
            double mi = m[i] * mag, mj = m[j] * mag;
            vx[i] -= dx * mj; vy[i] -= dy * mj; vz[i] -= dz * mj;
            vx[j] += dx * mi; vy[j] += dy * mi; vz[j] += dz * mi;
        }
    for (int i = 0; i < 5; i++) { x[i] += dt * vx[i]; y[i] += dt * vy[i]; z[i] += dt * vz[i]; }
}
double e = 0;
for (int i = 0; i < 5; i++)
{
    e += 0.5 * m[i] * (vx[i] * vx[i] + vy[i] * vy[i] + vz[i] * vz[i]);
    for (int j = i + 1; j < 5; j++)
    {
        double dx = x[i] - x[j], dy = y[i] - y[j], dz = z[i] - z[j];
        e -= m[i] * m[j] / Math.Sqrt(dx * dx + dy * dy + dz * dz);
    }
}
return e;
";

        public static double Native(int n)
        {
            double PI = 3.141592653589793, SM = 4 * PI * PI, DPY = 365.24;
            double[] x = new double[5], y = new double[5], z = new double[5], vx = new double[5], vy = new double[5], vz = new double[5], m = new double[5];
            x[0] = 0; y[0] = 0; z[0] = 0;
            vx[0] = 0 * DPY; vy[0] = 0 * DPY; vz[0] = 0 * DPY; m[0] = 1 * SM;
            x[1] = 4.84143144246472090e+00; y[1] = -1.16032004402742839e+00; z[1] = -1.03622044471123109e-01;
            vx[1] = 1.66007664274403694e-03 * DPY; vy[1] = 7.69901118419740425e-03 * DPY; vz[1] = -6.90460016972063023e-05 * DPY; m[1] = 9.54791938424326609e-04 * SM;
            x[2] = 8.34336671824457987e+00; y[2] = 4.12479856412430479e+00; z[2] = -4.03523417114321381e-01;
            vx[2] = -2.76742510726862411e-03 * DPY; vy[2] = 4.99852801234917238e-03 * DPY; vz[2] = 2.30417297573763929e-05 * DPY; m[2] = 2.85885980666130812e-04 * SM;
            x[3] = 1.28943695621391310e+01; y[3] = -1.51111514016986312e+01; z[3] = -2.23307578892655734e-01;
            vx[3] = 2.96460137564761618e-03 * DPY; vy[3] = 2.37847173959480950e-03 * DPY; vz[3] = -2.96589568540237556e-05 * DPY; m[3] = 4.36624404335156298e-05 * SM;
            x[4] = 1.53796971148509165e+01; y[4] = -2.59193146099879641e+01; z[4] = 1.79258772950371181e-01;
            vx[4] = 2.68067772490389322e-03 * DPY; vy[4] = 1.62824170038242295e-03 * DPY; vz[4] = -9.51592254519715870e-05 * DPY; m[4] = 5.15138902046611451e-05 * SM;
            double px0 = 0, py0 = 0, pz0 = 0;
            for (int i = 0; i < 5; i++) { px0 += vx[i] * m[i]; py0 += vy[i] * m[i]; pz0 += vz[i] * m[i]; }
            vx[0] = -px0 / SM; vy[0] = -py0 / SM; vz[0] = -pz0 / SM;
            double dt = 0.01;
            for (int s = 0; s < n; s++)
            {
                for (int i = 0; i < 5; i++)
                    for (int j = i + 1; j < 5; j++)
                    {
                        double dx = x[i] - x[j], dy = y[i] - y[j], dz = z[i] - z[j];
                        double d2 = dx * dx + dy * dy + dz * dz;
                        double mag = dt / (d2 * Math.Sqrt(d2));
                        double mi = m[i] * mag, mj = m[j] * mag;
                        vx[i] -= dx * mj; vy[i] -= dy * mj; vz[i] -= dz * mj;
                        vx[j] += dx * mi; vy[j] += dy * mi; vz[j] += dz * mi;
                    }
                for (int i = 0; i < 5; i++) { x[i] += dt * vx[i]; y[i] += dt * vy[i]; z[i] += dt * vz[i]; }
            }
            double e = 0;
            for (int i = 0; i < 5; i++)
            {
                e += 0.5 * m[i] * (vx[i] * vx[i] + vy[i] * vy[i] + vz[i] * vz[i]);
                for (int j = i + 1; j < 5; j++)
                {
                    double dx = x[i] - x[j], dy = y[i] - y[j], dz = z[i] - z[j];
                    e -= m[i] * m[j] / Math.Sqrt(dx * dx + dy * dy + dz * dz);
                }
            }
            return e;
        }
    }

    /// <summary>A node of binary-trees: a host class the script creates in bulk.</summary>
    public sealed class TreeNode
    {
        public TreeNode? L, R;
        public TreeNode(TreeNode? l, TreeNode? r) { L = l; R = r; }
    }

    /// <summary>Virtual calls with four derived classes in a hot loop (Shape.Area): the dispatch chain plus the call.</summary>
    public static class VirtualCalls
    {
        public const string Script = @"
abstract class Shape { public abstract double Area(); }
class Sq : Shape { public double S; public Sq(double s) { S = s; } public override double Area() => S * S; }
class Rect : Shape { public double W, H; public Rect(double w, double h) { W = w; H = h; } public override double Area() => W * H; }
class Tri : Shape { public double B, H; public Tri(double b, double h) { B = b; H = h; } public override double Area() => 0.5 * B * H; }
class Circ : Shape { public double R; public Circ(double r) { R = r; } public override double Area() => 3.0 * R * R; }
var a = new Shape[1000];
for (int i = 0; i < a.Length; i++) a[i] = (i & 3) == 0 ? (Shape)new Sq(i) : (i & 3) == 1 ? (Shape)new Rect(i, 2) : (i & 3) == 2 ? (Shape)new Tri(i, 4) : (Shape)new Circ(1);
double s = 0;
for (int k = 0; k < n; k++) for (int i = 0; i < a.Length; i++) s += a[i].Area();
return (long)s;
";

        abstract class Shape { public abstract double Area(); }
        sealed class Sq : Shape { public double S; public Sq(double s) { S = s; } public override double Area() => S * S; }
        sealed class Rect : Shape { public double W, H; public Rect(double w, double h) { W = w; H = h; } public override double Area() => W * H; }
        sealed class Tri : Shape { public double B, H; public Tri(double b, double h) { B = b; H = h; } public override double Area() => 0.5 * B * H; }
        sealed class Circ : Shape { public double R; public Circ(double r) { R = r; } public override double Area() => 3.0 * R * R; }

        public static long Native(int n)
        {
            var a = new Shape[1000];
            for (int i = 0; i < a.Length; i++) a[i] = (i & 3) == 0 ? new Sq(i) : (i & 3) == 1 ? new Rect(i, 2) : (i & 3) == 2 ? new Tri(i, 4) : (Shape)new Circ(1);
            double s = 0;
            for (int k = 0; k < n; k++) for (int i = 0; i < a.Length; i++) s += a[i].Area();
            return (long)s;
        }
    }

    /// <summary>binary-trees (Benchmarks Game): allocate and walk many small trees (host objects, GC). Returns the sum of all node counts.</summary>
    public static class BinaryTrees
    {
        // the same with the host class SlimCs.Workloads.TreeNode (exported)
        public const string ScriptHost = @"
using SlimCs.Workloads;
TreeNode Make(int d) => d == 0 ? new TreeNode(null, null) : new TreeNode(Make(d - 1), Make(d - 1));
int Check(TreeNode t) => t.L == null ? 1 : 1 + Check(t.L) + Check(t.R);
long total = Check(Make(n + 1));
var keep = Make(n);
for (int d = 4; d <= n; d += 2)
{
    int iters = 1 << (n - d + 4);
    for (int i = 0; i < iters; i++) total += Check(Make(d));
}
return total + Check(keep);
";

        // the node class written in the script itself
        public const string Script = @"
class TreeNode
{
    public TreeNode L, R;
    public TreeNode(TreeNode l, TreeNode r) { L = l; R = r; }
}
TreeNode Make(int d) => d == 0 ? new TreeNode(null, null) : new TreeNode(Make(d - 1), Make(d - 1));
int Check(TreeNode t) => t.L == null ? 1 : 1 + Check(t.L) + Check(t.R);
long total = Check(Make(n + 1));
var keep = Make(n);
for (int d = 4; d <= n; d += 2)
{
    int iters = 1 << (n - d + 4);
    for (int i = 0; i < iters; i++) total += Check(Make(d));
}
return total + Check(keep);
";

        static TreeNode Make(int d) => d == 0 ? new TreeNode(null, null) : new TreeNode(Make(d - 1), Make(d - 1));
        static int Check(TreeNode t) => t.L == null ? 1 : 1 + Check(t.L) + Check(t.R!);

        public static long Native(int n)
        {
            long total = Check(Make(n + 1));
            var keep = Make(n);
            for (int d = 4; d <= n; d += 2)
            {
                int iters = 1 << (n - d + 4);
                for (int i = 0; i < iters; i++) total += Check(Make(d));
            }
            return total + Check(keep);
        }
    }

    /// <summary>
    /// A* path finding on a 96x96 grid with random walls (4-neighbour, Manhattan heuristic, binary heap in arrays).
    /// `n` grids (seeds 1..n). Returns the sum of path lengths * 1000 + expanded nodes (-1 when no path).
    /// </summary>
    public static class AStar
    {
        public const string Script = @"
int W = 96, H = 96, cells = W * H;
int[] wall = new int[cells], g = new int[cells], closed = new int[cells], heapF = new int[cells * 4], heapN = new int[cells * 4];
int size = 0;
void Push(int f, int node)
{
    int i = size++;
    while (i > 0)
    {
        int p = (i - 1) >> 1;
        if (heapF[p] <= f) break;
        heapF[i] = heapF[p]; heapN[i] = heapN[p]; i = p;
    }
    heapF[i] = f; heapN[i] = node;
}
int Pop()
{
    int top = heapN[0];
    size--;
    int f = heapF[size], node = heapN[size], i = 0;
    while (true)
    {
        int c = 2 * i + 1;
        if (c >= size) break;
        if (c + 1 < size && heapF[c + 1] < heapF[c]) c++;
        if (heapF[c] >= f) break;
        heapF[i] = heapF[c]; heapN[i] = heapN[c]; i = c;
    }
    heapF[i] = f; heapN[i] = node;
    return top;
}
long total = 0;
for (int seed = 1; seed <= n; seed++)
{
    int s = seed;
    for (int i = 0; i < cells; i++) { s = s * 1103515245 + 12345; wall[i] = ((s >> 16) & 7) == 0 ? 1 : 0; g[i] = int.MaxValue; closed[i] = 0; }
    int goal = cells - 1;
    wall[0] = 0; wall[goal] = 0;
    size = 0;
    g[0] = 0;
    Push(W - 1 + H - 1, 0);
    int expanded = 0, found = -1;
    while (size > 0)
    {
        int cur = Pop();
        if (closed[cur] != 0) continue;
        closed[cur] = 1;
        expanded++;
        if (cur == goal) { found = g[cur]; break; }
        int cx = cur % W, cy = cur / W;
        for (int k = 0; k < 4; k++)
        {
            int nx = cx + (k == 0 ? 1 : k == 1 ? -1 : 0), ny = cy + (k == 2 ? 1 : k == 3 ? -1 : 0);
            if (nx < 0 || ny < 0 || nx >= W || ny >= H) continue;
            int nb = ny * W + nx;
            if (wall[nb] != 0 || closed[nb] != 0) continue;
            int ng = g[cur] + 1;
            if (ng < g[nb]) { g[nb] = ng; Push(ng + (W - 1 - nx) + (H - 1 - ny), nb); }
        }
    }
    total += (long)found * 1000 + expanded;
}
return total;
";

        public static long Native(int n)
        {
            int W = 96, H = 96, cells = W * H;
            int[] wall = new int[cells], g = new int[cells], closed = new int[cells], heapF = new int[cells * 4], heapN = new int[cells * 4];
            int size = 0;
            void Push(int f, int node)
            {
                int i = size++;
                while (i > 0)
                {
                    int p = (i - 1) >> 1;
                    if (heapF[p] <= f) break;
                    heapF[i] = heapF[p]; heapN[i] = heapN[p]; i = p;
                }
                heapF[i] = f; heapN[i] = node;
            }
            int Pop()
            {
                int top = heapN[0];
                size--;
                int f = heapF[size], node = heapN[size], i = 0;
                while (true)
                {
                    int c = 2 * i + 1;
                    if (c >= size) break;
                    if (c + 1 < size && heapF[c + 1] < heapF[c]) c++;
                    if (heapF[c] >= f) break;
                    heapF[i] = heapF[c]; heapN[i] = heapN[c]; i = c;
                }
                heapF[i] = f; heapN[i] = node;
                return top;
            }
            long total = 0;
            for (int seed = 1; seed <= n; seed++)
            {
                int s = seed;
                for (int i = 0; i < cells; i++) { s = s * 1103515245 + 12345; wall[i] = ((s >> 16) & 7) == 0 ? 1 : 0; g[i] = int.MaxValue; closed[i] = 0; }
                int goal = cells - 1;
                wall[0] = 0; wall[goal] = 0;
                size = 0;
                g[0] = 0;
                Push(W - 1 + H - 1, 0);
                int expanded = 0, found = -1;
                while (size > 0)
                {
                    int cur = Pop();
                    if (closed[cur] != 0) continue;
                    closed[cur] = 1;
                    expanded++;
                    if (cur == goal) { found = g[cur]; break; }
                    int cx = cur % W, cy = cur / W;
                    for (int k = 0; k < 4; k++)
                    {
                        int nx = cx + (k == 0 ? 1 : k == 1 ? -1 : 0), ny = cy + (k == 2 ? 1 : k == 3 ? -1 : 0);
                        if (nx < 0 || ny < 0 || nx >= W || ny >= H) continue;
                        int nb = ny * W + nx;
                        if (wall[nb] != 0 || closed[nb] != 0) continue;
                        int ng = g[cur] + 1;
                        if (ng < g[nb]) { g[nb] = ng; Push(ng + (W - 1 - nx) + (H - 1 - ny), nb); }
                    }
                }
                total += (long)found * 1000 + expanded;
            }
            return total;
        }
    }
}
