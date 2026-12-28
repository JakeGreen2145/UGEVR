using System;
using System.IO;
using System.Runtime.CompilerServices;

// Build delegates before sampling. Native adapters can dispatch to other
// threads, while a render loop measures only the thread doing the work.
static class NoAllocations
{
    public static void OnAnyThread(Action<bool, string> check, int count, Action<int> tick,
        [CallerFilePath] string file = "", [CallerLineNumber] int line = 0)
        => Measure(check, count, tick, 0, () => GC.GetTotalAllocatedBytes(true), file, line);

    public static void OnCurrentThread(Action<bool, string> check, int count, Action<int> tick,
        int start = 0, [CallerFilePath] string file = "", [CallerLineNumber] int line = 0)
        => Measure(check, count, tick, start, GC.GetAllocatedBytesForCurrentThread, file, line);

    static void Measure(Action<bool, string> check, int count, Action<int> tick, int start,
        Func<long> sample, string file, int line)
    {
        long before = sample();
        for (int i = 0; i < count; ++i) tick(start + i);
        long bytes = sample() - before;
        check(bytes == 0, Path.GetFileName(file) + " line " + line + " allocated " + bytes + " B");
    }
}
