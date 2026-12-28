using System;

namespace Ugevr
{
    // Record one primary outcome per completed check, even when several flags
    // apply. Each guard supplies its enum conversion once to avoid boxing.
    internal sealed class SrpGuardStats<TStatus, TFlags>
        where TStatus : struct, Enum where TFlags : struct, Enum
    {
        readonly Func<TStatus, int> index;
        readonly long[] counts;

        internal SrpGuardStats(TStatus highest, Func<TStatus, int> index)
        {
            this.index = index;
            counts = new long[index(highest) + 1];
        }

        internal TStatus LastStatus { get; private set; }
        internal TFlags LastFlags { get; private set; }
        internal long Total { get; private set; }
        internal long this[TStatus status] => counts[index(status)];

        internal void Record(TStatus status, TFlags flags)
        {
            ++counts[index(status)];
            ++Total;
            LastStatus = status;
            LastFlags = flags;
        }

        internal void Reset(TStatus initial)
        {
            Array.Clear(counts, 0, counts.Length);
            Total = 0;
            LastStatus = initial;
            LastFlags = default;
        }
    }
}
