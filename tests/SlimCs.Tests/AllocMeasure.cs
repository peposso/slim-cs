namespace SlimCs.Tests;

/// <summary>Allocation checks that a one-off runtime allocation does not fail.</summary>
static class Alloc
{
    /// <summary>
    /// Bytes allocated on this thread by body: the least of up to tries runs. An allocation per call shows in every run;
    /// a one-off one inside the runtime during a run (seen: 7608 bytes, 1 run in 40 of tools/test_loop.sh) does not repeat.
    /// </summary>
    public static long Min(Action body, int tries = 3)
    {
        long best = long.MaxValue;
        for (int i = 0; i < tries && best > 0; i++)
        {
            long before = GC.GetAllocatedBytesForCurrentThread();
            body();
            best = Math.Min(best, GC.GetAllocatedBytesForCurrentThread() - before);
        }
        return best;
    }
}
