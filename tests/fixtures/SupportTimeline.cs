using System;
using System.IO;
using Ugevr;

// Compile alongside the real ring writer without the player or Unity.
static class SupportTimeline
{
    static void Main(string[] args)
    {
        var timeline = new SessionTimeline(args[0], args[1], int.Parse(args[2]));
        for (ulong i = 1; i <= 4096; ++i)
            timeline.Record("camera", "987654321", 2, i, i, 1);

        // Block one publication, then let ordinary transitions retry the dirty ring.
        string destination = Path.Combine(args[0], "injector-timeline.yaml");
        Directory.CreateDirectory(destination);
        timeline.Flush();
        Directory.Delete(destination);
        timeline.Observe(true, true, true, "active", 2, 4097, 4097, 2);
        timeline.Flush();

        Console.WriteLine("{0} {1} {2} {3}", timeline.Total, timeline.Written,
                          timeline.Dropped, timeline.Failures);
    }
}
