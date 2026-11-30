// Hot-update assembly: compiled to IL and run by HybridCLR's interpreter in the player (loaded with Assembly.Load).
// The same bodies as Main/Bench.cs's C# versions and the engine comparison (unity/SlimCs.Unity/Assets/Tests/Engines.cs).
namespace HotPerf
{
    public static class Workloads
    {
        public static int Loop(int n) { int s = 0; for (int i = 0; i < n; i++) s += i & 7; return s; }
        public static int Fib(int n) { int a = 0, b = 1; for (int i = 0; i < n; i++) { int t = a + b; a = b; b = t; } return a; }
        public static float G(float x) => x * x + 1;
        public static double Float(int n) { double s = 0; for (int i = 1; i <= n; i++) { double x = i; s += 1.0 / (x * x); } return s; }
    }
}
