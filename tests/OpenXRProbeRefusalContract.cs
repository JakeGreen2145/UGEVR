using System;

static class OpenXRProbeRefusalContract
{
    static void Main()
    {
        if (OpenXRProbeRefusal.Complete(true, 1, false, false, true) ||
            OpenXRProbeRefusal.Complete(true, 1, true, false, true) ||
            !OpenXRProbeRefusal.Complete(true, 1, true, true, false) ||
            !OpenXRProbeRefusal.Complete(false, 0, true, true, false))
            throw new Exception("Incorrect refusal completion");
        ExpectInvalid(2, false, false, true);
        ExpectInvalid(1, true, true, true);
        for (ulong pair = 1; pair <= 8; ++pair)
            OpenXRDepthProgress.Check(pair, pair + 1, pair * 11111111UL, (int)pair + 2,
                pair + 1, "Submitted", "Running");
        ExpectDepthRefusal(8, 9, 88888888, 8, 8, "Submitted", "Drained");
        ExpectDepthRefusal(8, 9, 88888888, 9, 9, "Submitted", "Running");
        ExpectDepthRefusal(8, 9, 88888888, 10, 8, "Submitted", "Running");
        ExpectDepthRefusal(8, 9, 88888888, 10, 9, "Skipped", "Running");
        ExpectDepthRefusal(8, 9, 88888888, 10, 9, "Submitted", "Failed");
        ExpectDepthRefusal(8, 9, 77777777, 10, 9, "Submitted", "Running");
        ExpectDepthRefusal(8, 8, 88888888, 10, 8, "Submitted", "Running");
        ExpectDepthRefusal(9, 10, 99999999, 11, 10, "Submitted", "Running");
    }

    static void ExpectDepthRefusal(ulong pair, ulong frame, ulong time, int tick, ulong finished,
        string outcome, string state)
    {
        try { OpenXRDepthProgress.Check(pair, frame, time, tick, finished, outcome, state); }
        catch (InvalidOperationException) { return; }
        throw new Exception("Accepted invalid depth completion");
    }

    static void ExpectInvalid(ulong submitted, bool stopped, bool drained, bool eyesLive)
    {
        try { OpenXRProbeRefusal.Complete(true, submitted, stopped, drained, eyesLive); }
        catch (InvalidOperationException) { return; }
        throw new Exception("Accepted invalid overlap snapshot");
    }
}
