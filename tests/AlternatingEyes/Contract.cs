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

    static void MovingChart()
    {
        var history = new StereoCaptureHistory();
        history.Reset();
        const StereoCadence alternating = StereoCadence.Alternating, sync = StereoCadence.Sequential;
        var pixels = new[] {new byte[160],new byte[160]};
        var calls = new List<int>();
        // Synthetic clock ticks are milliseconds. The chart moves one pixel
        // per ms, with a fixed eight-pixel disparity at equal scene time.
        StereoMirrorFrame? Draw(StereoCadence mode, int frame, int pose, int left, int right,
                                int leftReturn, int rightReturn)
        {
            calls.Clear();
            return history.Capture(mode,frame,1,eye =>
            {
                calls.Add(eye);
                var line = pixels[eye];
                Array.Clear(line);
                line[eye==0 ? left : right] = 1;
                return new EyeCapture(history.Generation,eye,frame,pose,eye==0 ? leftReturn : rightReturn);
            },()=>Math.Max(leftReturn,rightReturn),50);
        }

        void Measure(StereoMirrorFrame pair, int leftFrame, int rightFrame, int poseSkew,
                     int imageSkew, int signedMotion)
        {
            int left = Array.IndexOf(pixels[0],(byte)1);
            int right = Array.IndexOf(pixels[1],(byte)1);
            Check(left>=0 && right>=0 && left-right-8==signedMotion);
            Check(pair.Left.Frame==leftFrame && pair.Right.Frame==rightFrame &&
                  pair.Left.Generation==history.Generation && pair.Right.Generation==history.Generation);
            Check(pair.PoseSkewTicks==poseSkew && pair.ImageSkewTicks==imageSkew);
            Check(left-54==pair.Left.PoseTicks-100 && right-46==pair.Right.PoseTicks-100);
            Console.WriteLine($"{pair.Cadence} frame {pair.DisplayFrame}: pose {pair.PoseSkewTicks} ms, image {pair.ImageSkewTicks} ms, motion {left-right-8} px");
        }

        Check(Draw(alternating,1,100,54,-1,102,0)==null);
        var first = Draw(alternating,2,110,-1,56,0,113).Value;
        Measure(first,1,2,10,11,-10);
        var second = Draw(alternating,3,123,77,-1,124,0).Value;
        Measure(second,3,2,13,11,13);
        var returned = Draw(sync,4,131,85,77,133,136).Value;
        Check(returned.Cadence==sync && history.Generation>second.Left.Generation &&
              string.Join(",",calls)=="0,1");
        Measure(returned,4,4,0,3,0);

        // Restarting alternation cannot offer the old sequential right eye.
        Check(Draw(alternating,5,140,94,-1,142,0)==null && string.Join(",",calls)=="0");
        Check(history.Generation>returned.Left.Generation);
        var previous = Draw(alternating,6,149,-1,95,0,151).Value;
        Measure(previous,5,6,9,9,-9);
        // Even plausible new stamps cannot admit an old-generation right
        // eye after a successful left draw. Discard the partial pair.
        int draws=0;
        Refuses(()=>history.Capture(sync,7,1,eye=>
        {
            draws++;
            return new EyeCapture(eye==0 ? history.Generation : previous.Right.Generation,
                                  eye,7,160,162+eye);
        },()=>164,50));
        Check(draws==2);
        Measure(Draw(sync,8,170,124,116,171,175).Value,8,8,0,4,0);
        Refuses(()=>history.Capture(alternating,9,1,eye=>
            new EyeCapture(history.Generation,eye,9,174,176),()=>177,50));
    }

    static void Main()
    {
        MovingChart();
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
