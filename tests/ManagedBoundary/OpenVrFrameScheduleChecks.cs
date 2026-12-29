using System;
using Ugevr;

static class OpenVrFrameScheduleChecks
{
    static void Run(Action<bool, string> check)
    {
        var s = new OpenVrFrameSchedule();
        check(s.Idle && s.Generation == 1 && s.Frame == 0, "first OpenVR generation");
        check(!s.BeginPose(5, 1) && s.AwaitingPose && s.Frame == 1, "normal pose");
        check(s.Expired(6.1f), "startup pose timeout still applies before the first render");
        check(!s.TrySpendWait(0, 5) && !s.TrySpendWait(3, 6), "only spend on request frame");
        s.DropPose();
        s.BeginPose(6, 2);
        check(s.TrySpendWait(3, 6) && !s.TrySpendWait(3, 6), "one bounded wait per pose");
        check(s.Submit(17, true, false, 7, 3, 42) && s.CanAdvanceEarly, "steady submit");
        check(!s.Expired(11) && s.Expired(33.1f), "only initial submit admits bounded render-thread warm-up");
        s.CompleteSubmit();
        check(s.BeginPose(8, 4) && s.Handoff && s.HandoffAt == 42 && s.PoseFrame == 7 &&
            s.Camera == 17 && s.TrySpendWait(2, 8), "next pose belongs to the submit callback");
        check(!s.Expired(8) && s.Expired(8.1f), "handoff retains the original deadline");
        check(!s.Submit(18, true, true, 9, 5, 0), "capture requires a standalone submit");
        s.QueueMirror();
        check(s.Expired(10.1f), "later submits retain their five-second deadline");
        check(!s.CanAdvanceEarly && s.AwaitingSubmit, "mirror blocks early pose advancement");
        s.CompleteSubmit();
        check(!s.BeginPose(10, 6) && !s.Handoff, "capture never claims the next pose");
        s.Submit(18, true, false, 10, 7, 0);
        s.CompleteSubmit();
        check(s.BeginDrain(8) && !s.BeginDrain(9), "one drain per generation");
        s.DropPose();
        check(!s.CompleteDrain(1) && s.Draining && s.Expired(13.1f), "stale callbacks cannot cancel a drain");
        check(s.CompleteDrain(2) && !s.CompleteDrain(2), "only one matching acknowledgement");
        s.Restart();
        check(s.Generation == 3 && s.Frame == 0 && s.Camera == 0 && !s.BeginPose(11, 14),
            "resize retires the pending handoff and previous camera");
        s.Submit(18, false, false, 11, 14, 0);
        check(s.Expired(19.1f), "resize does not rearm startup allowance");
        s.AbortSubmit();
        var failed = new OpenVrFrameSchedule();
        failed.BeginPose(1, 0);
        failed.Submit(1, false, false, 1, 1, 0);
        failed.AbortSubmit();
        failed.BeginPose(2, 2);
        failed.Submit(1, false, false, 2, 2, 0);
        check(failed.Expired(7.1f), "aborted startup does not extend later submissions");
        long start = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 10000; ++i)
        {
            s.BeginPose(i, i);
            s.Submit(2, true, i % 2 == 0, i, i, i);
            s.CompleteSubmit();
        }
        check(GC.GetAllocatedBytesForCurrentThread() == start, "steady and capture transitions allocate nothing");
    }
}
