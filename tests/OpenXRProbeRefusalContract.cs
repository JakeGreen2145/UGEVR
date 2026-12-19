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
    }

    static void ExpectInvalid(ulong submitted, bool stopped, bool drained, bool eyesLive)
    {
        try { OpenXRProbeRefusal.Complete(true, submitted, stopped, drained, eyesLive); }
        catch (InvalidOperationException) { return; }
        throw new Exception("Accepted invalid overlap snapshot");
    }
}
