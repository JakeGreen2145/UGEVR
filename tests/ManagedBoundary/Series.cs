using System;

// Run every sample in order, including stateful ones. Stop on the first mismatch.
internal static class Series
{
    public static void Check(Action<bool,string> assert, string name, int first, int endExclusive,
                             Func<int,bool> matches)
    {
        Verify(assert, name, first, endExclusive, i => matches(i) ? null : "mismatch");
    }

    // A null diagnostic means the sample passed.
    public static void Verify(Action<bool,string> assert, string name, int first, int endExclusive,
                              Func<int,string> failureAt)
    {
        if (endExclusive <= first) throw new ArgumentOutOfRangeException(nameof(endExclusive));
        string failure = null;
        for (int i = first; i < endExclusive; i++)
        {
            string reason = failureAt(i);
            if (reason == null) continue;
            failure = $"{name} failed at index {i}: {reason}";
            break;
        }
        assert(failure == null, failure ?? name);
    }
}
