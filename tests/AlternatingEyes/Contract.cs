using System;
using System.Collections.Generic;
using Ugevr;

static class Contract
{
    static void Check(bool condition)
    {
        if (!condition) throw new Exception("Stereo cadence contract failed");
    }

    static void Refuses(Action action)
    {
        try { action(); }
        catch (InvalidOperationException) { return; }
        throw new Exception("Invalid history accepted");
    }

    static void Main()
    {
        var history = new StereoCaptureHistory();
        var calls = new List<int>();
        int frame = 1;
        long ticks = 10;
        StereoCadence mode = StereoCadence.Alternating;
        EyeCapture Render(int eye)
        {
            calls.Add(eye);
            long pose = mode == StereoCadence.Sequential ? 10 : ticks;
            ticks += 2;
            return new EyeCapture(history.Generation, eye, frame, pose, ticks);
        }
        StereoMirrorFrame? Capture(long age = 10) => history.Capture(mode, frame, 0, Render, () => ticks, age);

        history.Reset();
        Check(Capture() == null);
        frame++;
        var second = Capture().Value;
        frame++;
        var third = Capture().Value;
        Check(string.Join(",", calls) == "0,1,0" && second.Left.Frame == 1 && second.Right.Frame == 2 &&
            third.Left.Frame == 3 && third.Right.Frame == 2 && second.Left.PoseTicks < second.Right.PoseTicks &&
            second.Left.ImageTicks < second.Right.ImageTicks && second.Cadence == mode &&
            second.SelectedEye == 0 && second.DisplayFrame == 2);
        Refuses(() => Capture());
        frame++;
        Check(Capture() == null);
        frame += 2;
        Refuses(() => Capture());
        frame++;
        Check(Capture() == null);
        frame++;
        Refuses(() => Capture(2));
        frame++;
        Check(Capture() == null);
        frame++;
        Refuses(() => history.Capture(mode, frame, 0, eye =>
            new EyeCapture(history.Generation - 1, eye, frame, ticks, ticks + 1), () => ticks + 1, 10));

        history.Reset();
        mode = StereoCadence.Sequential;
        ticks = 10;
        calls.Clear();
        var pair = Capture().Value;
        Check(string.Join(",", calls) == "0,1" && pair.Left.Frame == pair.Right.Frame &&
            pair.Left.PoseTicks == pair.Right.PoseTicks && pair.Left.ImageTicks < pair.Right.ImageTicks);
        frame++;
        Refuses(() => history.Capture(mode, frame, 0, eye => throw new InvalidOperationException(), () => ticks, 10));
        mode = StereoCadence.Alternating;
        Check(Capture() == null);
        Console.WriteLine("Alternating and sequential capture history checks passed");
    }
}
