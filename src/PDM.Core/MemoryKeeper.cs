using System.Runtime;

namespace PDM.Core;

/// <summary>
/// Keeps the heap small. On a CPU with a large cache the runtime lets tens of megabytes of garbage pile up before the
/// first collection, and the setting that lowers this is only read from the environment, so it can't ship with the app.
/// </summary>
public static class MemoryKeeper
{
    private const long Budget = 4 * 1024 * 1024; // opening 64 secure connections allocates about 30 MB, nearly all short-lived
    private const int SettleEvery = 30_000;
    private static long _last, _released, _releasedAt = -SettleEvery;
    private static long _tickBytes;
    private static int _count;

    /// <summary>Collects when enough was allocated since the last time. Cheap to call; the heap is small, so a collection takes a few ms at most.</summary>
    public static void Check()
    {
        var now = GC.GetTotalAllocatedBytes();
        var last = Interlocked.Read(ref _last);
        if (now - last < Budget || Interlocked.CompareExchange(ref _last, now, last) != last) return;
        GC.Collect(Interlocked.Increment(ref _count) % 4 == 0 ? 2 : 1, GCCollectionMode.Forced, true);
    }

    /// <summary>
    /// Called every second while downloading. Once the burst of opening connections is over, the pages it needed go back
    /// to Windows; left alone the runtime keeps them for the whole download.
    /// </summary>
    public static void Tick()
    {
        Check();
        var now = GC.GetTotalAllocatedBytes();
        var quiet = now - Interlocked.Exchange(ref _tickBytes, now) < Budget / 4;
        if (quiet && now - Interlocked.Read(ref _released) > Budget * 2 && Environment.TickCount64 - Interlocked.Read(ref _releasedAt) > SettleEvery) Release();
    }

    /// <summary>Compacts everything and returns the free memory to Windows.</summary>
    public static void Release()
    {
        GCSettings.LargeObjectHeapCompactionMode = GCLargeObjectHeapCompactionMode.CompactOnce;
        GC.Collect(2, GCCollectionMode.Aggressive, true, true);
        GC.WaitForPendingFinalizers(); // sockets and certificates hold native memory
        GC.Collect(2, GCCollectionMode.Aggressive, true, true);
        var now = GC.GetTotalAllocatedBytes();
        Interlocked.Exchange(ref _last, now);
        Interlocked.Exchange(ref _released, now);
        Interlocked.Exchange(ref _releasedAt, Environment.TickCount64);
    }
}
