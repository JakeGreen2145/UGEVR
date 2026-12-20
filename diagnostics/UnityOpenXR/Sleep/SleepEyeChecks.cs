using System;

static class SleepEyeChecks
{
    static void Eye(SleepEyeTrace trace, int tick, int target)
    {
        trace.Record(true, tick, 9, target);
        trace.Record(false, tick, 9, target);
    }

    static void Replay(string fault)
    {
        var trace = new SleepEyeTrace();
        for (int i = 1; i <= 8; i++)
        {
            int tick = 20 + i + (i > 5 && fault != "short" ? 5 : 0);
            if (i == 6)
            {
                if (fault == "idle") Eye(trace, tick-2, -7);
                if (fault == "nested") trace.Record(true, tick, 9, -7);
                if (fault == "after") trace.Record(false, tick, 9, -7);
                trace.Record(true, tick, 9, -7);
                trace.Record(false, tick, fault == "camera" ? 10 : 9, fault == "retarget" ? 5 : -7);
                if (fault != "missing") Eye(trace, tick, fault == "alias" ? -7 : 5);
            }
            else { Eye(trace, tick, -7); Eye(trace, tick, 5); }
            string line = trace.Pair((ulong)i, tick, fault == "order" ? 5 : -7, fault == "order" ? -7 : 5);
            if (i == 6 && line != " unity=31 left=-7 right=5 eyes=12") throw new Exception("Wrong wake eyes");
        }
        if (fault == "late") Eye(trace, 40, -7);
        if (trace.Drain() != " eyes=16") throw new Exception("Wrong final eyes");
        if (fault == "twice") trace.Drain();
    }

    static void Main()
    {
        Replay("");
        foreach (string fault in new[] { "short", "idle", "nested", "after", "camera", "retarget",
            "missing", "alias", "order", "late", "twice" })
        {
            try { Replay(fault); }
            catch (InvalidOperationException) { continue; }
            throw new Exception("Accepted " + fault);
        }
        Console.WriteLine("PASS sleep eye callbacks, wake gap, exact targets, drain and 11 refusals");
    }
}
