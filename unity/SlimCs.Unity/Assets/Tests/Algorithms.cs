// Everyday algorithms as perf workloads (same shape as Workloads.cs): a native C# version and the same program as a
// SlimCs script, each returning a checksum. Scripts take one int parameter `n` (the size).
// The same file is used by bench/SlimCs.Benchmarks and unity/SlimCs.Unity/Assets/Tests: keep the copies equal.
using System;
using System.Collections.Generic;

namespace SlimCs.Workloads
{
    /// <summary>Quicksort (Hoare partition, middle pivot, recursive) of n pseudo-random ints. Returns a position-weighted sum.</summary>
    public static class QuickSort
    {
        public const string Script = @"
var a = new int[n];
uint x = 12345;
for (int i = 0; i < n; i++) { x = x * 1664525 + 1013904223; a[i] = (int)(x >> 8); }
void Sort(int lo, int hi)
{
    while (lo < hi)
    {
        int p = a[(lo + hi) >> 1], i = lo, j = hi;
        while (i <= j)
        {
            while (a[i] < p) i++;
            while (a[j] > p) j--;
            if (i <= j) { int t = a[i]; a[i] = a[j]; a[j] = t; i++; j--; }
        }
        if (j - lo < hi - i) { Sort(lo, j); lo = i; } else { Sort(i, hi); hi = j; }
    }
}
Sort(0, n - 1);
long s = 0;
for (int i = 0; i < n; i++) s += (long)a[i] * (i & 15);
return s;
";

        public static long Native(int n)
        {
            var a = new int[n];
            uint x = 12345;
            for (int i = 0; i < n; i++) { x = x * 1664525 + 1013904223; a[i] = (int)(x >> 8); }
            Sort(a, 0, n - 1);
            long s = 0;
            for (int i = 0; i < n; i++) s += (long)a[i] * (i & 15);
            return s;
        }

        static void Sort(int[] a, int lo, int hi)
        {
            while (lo < hi)
            {
                int p = a[(lo + hi) >> 1], i = lo, j = hi;
                while (i <= j)
                {
                    while (a[i] < p) i++;
                    while (a[j] > p) j--;
                    if (i <= j) { int t = a[i]; a[i] = a[j]; a[j] = t; i++; j--; }
                }
                if (j - lo < hi - i) { Sort(a, lo, j); lo = i; } else { Sort(a, i, hi); hi = j; }
            }
        }
    }

    /// <summary>CRC-32 (IEEE, table driven) of n pseudo-random bytes: uint shifts, xor, byte[] and a lookup table.</summary>
    public static class Crc32
    {
        public const string Script = @"
var table = new uint[256];
for (uint i = 0; i < 256; i++)
{
    uint c = i;
    for (int k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
    table[i] = c;
}
var data = new byte[n];
uint x = 1;
for (int i = 0; i < n; i++) { x = x * 1103515245 + 12345; data[i] = (byte)(x >> 16); }
uint crc = 0xFFFFFFFFu;
for (int i = 0; i < n; i++) crc = table[(crc ^ data[i]) & 0xFF] ^ (crc >> 8);
return (long)(crc ^ 0xFFFFFFFFu);
";

        public static long Native(int n)
        {
            var table = new uint[256];
            for (uint i = 0; i < 256; i++)
            {
                uint c = i;
                for (int k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
                table[i] = c;
            }
            var data = new byte[n];
            uint x = 1;
            for (int i = 0; i < n; i++) { x = x * 1103515245 + 12345; data[i] = (byte)(x >> 16); }
            uint crc = 0xFFFFFFFFu;
            for (int i = 0; i < n; i++) crc = table[(crc ^ data[i]) & 0xFF] ^ (crc >> 8);
            return (long)(crc ^ 0xFFFFFFFFu);
        }
    }

    /// <summary>FNV-1a 64-bit hash of n strings ("key" + i): string chars, ulong multiply / xor.</summary>
    public static class Fnv
    {
        public const string Script = @"
ulong total = 0;
for (int i = 0; i < n; i++)
{
    string s = ""key"" + i;
    ulong h = 14695981039346656037ul;
    for (int k = 0; k < s.Length; k++) { h ^= s[k]; h *= 1099511628211ul; }
    total ^= h;
}
return (long)total;
";

        public static long Native(int n)
        {
            ulong total = 0;
            for (int i = 0; i < n; i++)
            {
                string s = "key" + i;
                ulong h = 14695981039346656037ul;
                for (int k = 0; k < s.Length; k++) { h ^= s[k]; h *= 1099511628211ul; }
                total ^= h;
            }
            return (long)total;
        }
    }

    /// <summary>Sieve of Eratosthenes up to n: bool[] and nested loops. Returns the prime count * 1e9 + the largest prime.</summary>
    public static class Sieve
    {
        public const string Script = @"
var comp = new bool[n + 1];
int count = 0, last = 0;
for (int i = 2; i <= n; i++)
{
    if (comp[i]) continue;
    count++; last = i;
    for (long j = (long)i * i; j <= n; j += i) comp[(int)j] = true;
}
return count * 1000000000L + last;
";

        public static long Native(int n)
        {
            var comp = new bool[n + 1];
            int count = 0, last = 0;
            for (int i = 2; i <= n; i++)
            {
                if (comp[i]) continue;
                count++; last = i;
                for (long j = (long)i * i; j <= n; j += i) comp[(int)j] = true;
            }
            return count * 1000000000L + last;
        }
    }

    /// <summary>Counting with a host Dictionary&lt;int, int&gt; (n pseudo-random keys in 0..4999): TryGetValue / indexer calls.</summary>
    public static class DictCount
    {
        public const string Script = @"
using System.Collections.Generic;
var d = new Dictionary<int, int>();
uint x = 7;
for (int i = 0; i < n; i++)
{
    x = x * 1664525 + 1013904223;
    int k = (int)((x >> 8) % 5000);
    d.TryGetValue(k, out int c);
    d[k] = c + 1;
}
long s = 0;
foreach (var kv in d) s += (long)kv.Key * kv.Value;
return s * 10000 + d.Count;
";

        public static long Native(int n)
        {
            var d = new Dictionary<int, int>();
            uint x = 7;
            for (int i = 0; i < n; i++)
            {
                x = x * 1664525 + 1013904223;
                int k = (int)((x >> 8) % 5000);
                d.TryGetValue(k, out int c);
                d[k] = c + 1;
            }
            long s = 0;
            foreach (var kv in d) s += (long)kv.Key * kv.Value;
            return s * 10000 + d.Count;
        }
    }
}
