using System;
using System.Collections.Generic;
using Ugevr;

// Offline only. The texture producer and pose recorder have separate inputs.
// Matching reads the stamp, never the geometry used to score the association.
static class DelayedStereoChecks
{
    const int Width = 256;
    const int Marker = 0xffffff;
    readonly record struct Sample(int Generation, int Frame, int TimeMs, double HeadX);
    readonly record struct Pair(int[] Left, int[] Right);

    // Each eye has a stamp row and a scanline. Marker positions are independently
    // supplied chart observations, not projections made by the pose recorder.
    static int[] Eye(int side, int generation, int frame, int timeMs, int column)
    {
        var pixels = new int[2 * Width];
        pixels[0] = side;
        pixels[1] = generation;
        pixels[2] = frame;
        pixels[3] = timeMs;
        pixels[Width + column] = Marker;
        return pixels;
    }

    static Pair Capture(int generation, int frame, int timeMs, int left, int right) =>
        new(Eye(1, generation, frame, timeMs, left), Eye(2, generation, frame, timeMs, right));

    sealed class Recorder
    {
        readonly Queue<Sample> recent = new();
        int generation;
        Sample latest;

        public void Reset(int next)
        {
            if (next <= generation) throw new ArgumentOutOfRangeException(nameof(next));
            generation = next;
            recent.Clear();
            latest = default;
        }

        public bool Record(Sample sample)
        {
            if (generation == 0 || sample.Generation != generation || sample.Frame <= latest.Frame ||
                sample.TimeMs <= latest.TimeMs || !double.IsFinite(sample.HeadX)) return false;
            recent.Enqueue(sample);
            if (recent.Count > 3) recent.Dequeue();
            latest = sample;
            return true;
        }

        public Sample? Associate(Pair pair, int submitMs, int maxDelay)
        {
            var (left, right) = pair;
            if (recent.Count == 0 || maxDelay < 0 || maxDelay > 2 || submitMs < latest.TimeMs ||
                left?.Length != 2 * Width || right?.Length != 2 * Width ||
                left[0] != 1 || right[0] != 2 || left[1] != generation ||
                !left.AsSpan(1, 3).SequenceEqual(right.AsSpan(1, 3))) return null;

            foreach (var pose in recent)
                if (pose.Frame == left[2] && pose.TimeMs == left[3] &&
                    latest.Frame - pose.Frame <= maxDelay && submitMs - pose.TimeMs <= 25)
                    return pose;
            return null;
        }
    }

    // Point at (targetX,0,2) metres, 1000 px focal length and 64 mm IPD.
    static double Error(int[] eye, Sample pose, double offset, double targetX = 0)
    {
        int column = Array.IndexOf(eye, Marker, Width) - Width;
        RigidPose At(double x) => new(new Position(x, 0, 0), Orientation.Identity);
        var view = TrackingMath.ComposeEye(At(0), At(pose.HeadX), At(offset),
            new TrackingOrigin(), 1, true);
        return Math.Abs(column - (128 + 1000 * (targetX - view.Position.X) / 2));
    }

    static void MovingTarget(Action<bool, string> check)
    {
        var recorder = new Recorder();
        // Independently tabulated raster observations. The replacement reuses
        // all three frame/time keys with different head motion and scene motion.
        var retired = new[] { Capture(9,41,109,138,106), Capture(9,42,121,141,109), Capture(9,43,131,146,114) };
        var fresh = new[] { Capture(10,41,109,124,92), Capture(10,42,121,117,85), Capture(10,43,131,112,80) };
        int[] times = {109,121,131};
        int[] sceneErrors = {22,10,0};
        int[] staleErrors = {14,24,34};
        foreach (int generation in new[] {9,10})
        {
            recorder.Reset(generation);
            bool replacement = generation == 10;
            var head = replacement ? new[] {.020,.010,0} : new[] {.012,.030,.040};
            double Target(int ms) => replacement ? -.020 - .002*(ms-109) : .002*(ms-109);
            for (int i = 0; i < times.Length; i++)
                check(recorder.Record(new(generation,41+i,times[i],head[i])), "Moving target pose recorded");
            for (int i = 0; i < times.Length; i++)
            {
                int delay = 2-i;
                var pair = replacement ? fresh[i] : retired[i];
                if (replacement)
                {
                    check(recorder.Associate(retired[i],134,delay) == null &&
                          recorder.Associate(new(retired[i].Left,pair.Right),134,delay) == null &&
                          recorder.Associate(new(pair.Left,retired[i].Right),134,delay) == null,
                          "Reused keys cannot admit a retired pair or either retired eye");
                    check(!recorder.Record(new(9,44,132,.050)), "Retired pose cannot advance the new generation");
                }
                var match = recorder.Associate(pair,134,delay);
                check(match == new Sample(generation,41+i,times[i],head[i]), "Exact moving geometry source after refusals");
                var pose = match.Value;
                void Measure(int[] eye, int[] oldEye, double offset)
                {
                    double source = Target(pose.TimeMs);
                    check(Error(eye,pose,offset,source) < 1e-8, "Matched pose and source-time target align");
                    check(Math.Abs(Error(eye,pose,offset,Target(131))-sceneErrors[i]) < 1e-8,
                          "Matching the pose alone cannot remove target motion");
                    if (!replacement) return;
                    // A valid new stamp on stale pixels passes association. Score
                    // the scanline separately so matching cannot conceal this.
                    var stale = (int[])eye.Clone();
                    Array.Copy(oldEye,Width,stale,Width,Width);
                    var mixed = offset < 0 ? new Pair(stale,pair.Right) : new Pair(pair.Left,stale);
                    check(recorder.Associate(mixed,134,delay) == pose &&
                          Math.Abs(Error(stale,pose,offset,source)-staleErrors[i]) < 1e-8,
                          "Detect retired pixels beneath a current stamp");
                }
                Measure(pair.Left,retired[i].Left,-.032);
                Measure(pair.Right,retired[i].Right,.032);
            }
        }
    }

    public static void Run(Action<bool, string> check)
    {
        MovingTarget(check);
        var history = new Recorder();
        history.Reset(7);
        var first = new Sample(7, 41, 109, .012);
        var second = new Sample(7, 42, 121, .030);
        var current = new Sample(7, 43, 131, .040);
        check(history.Record(first) && history.Record(second) && history.Record(current),
            "Record three irregularly spaced poses");

        // Fixed raster observations for 12, 30 and 40 mm of head translation.
        var two = Capture(7, 41, 109, 138, 106);
        var one = Capture(7, 42, 121, 129, 97);
        var now = Capture(7, 43, 131, 124, 92);
        void Measure(Pair pair, int delay, Sample expected, int age, int pixels)
        {
            var matched = history.Associate(pair, 134, delay);
            check(matched == expected && 134 - matched.Value.TimeMs == age, "Exact source pose and age");
            (double Before, double After) Score(int[] eye, double offset)
            {
                double before = Error(eye, current, offset);
                double after = Error(eye, matched.Value, offset);
                check(Math.Abs(before - pixels) < 1e-8 && after < 1e-8, "Per-eye registration error");
                return (before, after);
            }
            var left = Score(pair.Left, -.032);
            var right = Score(pair.Right, .032);
            Console.WriteLine(FormattableString.Invariant(
                $"Stereo delay {delay} frames, pose age {134 - matched.Value.TimeMs} ms, L {left.Before:F3} -> {left.After:F3} px, R {right.Before:F3} -> {right.After:F3} px"));
        }
        Measure(now, 0, current, 3, 0);
        Measure(one, 1, second, 13, 5);
        Measure(two, 2, first, 25, 14);
        var moved = Capture(7, 42, 121, 130, 97);
        var sameStamp = history.Associate(moved, 134, 2);
        check(sameStamp == second && Math.Abs(Error(moved.Left, sameStamp.Value, -.032) - 1) < 1e-8,
            "Correct stamps cannot conceal a displaced chart marker");

        void Reject(Pair pair, string reason, int submit = 134, int bound = 2) =>
            check(history.Associate(pair, submit, bound) == null, reason);
        Reject(two, "Outside selected delay", bound: 1);
        Reject(one, "Disabled compensation", bound: 0);
        Reject(now, "Negative bound", bound: -1);
        Reject(now, "Excessive bound", bound: 3);
        Reject(two, "One millisecond too old", 135);
        Reject(now, "Submission precedes latest pose", 130);
        Reject(default, "No textures");
        Reject(new(one.Left, new int[4]), "Truncated eye");
        Reject(new(one.Right, one.Left), "Swapped eyes");
        Reject(new(two.Left, one.Right), "Mixed source frames");
        Reject(Capture(7, 42, 109, 129, 97), "Frame and time from different samples");
        Reject(Capture(7, 44, 133, 124, 92), "Unknown future frame");
        check(!history.Record(new(7, 44, 132, double.NaN)) &&
              !history.Record(new(7, 44, 132, double.PositiveInfinity)) &&
              !history.Record(new(7, 43, 132, 0)) && !history.Record(new(7, 44, 131, 0)) &&
              !history.Record(new(8, 44, 132, 0)), "Invalid poses cannot advance history");
        check(history.Associate(two, 134, 2) == first, "Refusals preserve valid history");
        check(history.Record(new(7, 46, 133, .05)), "Dropped frames");
        Reject(now, "Frame gap exceeds bound despite recent sample");

        history.Reset(8);
        Reject(now, "Reset clears history");
        var replacement = current with { Generation = 8 };
        var fresh = Capture(8, 43, 131, 124, 92);
        check(history.Record(replacement), "Reused frame and timestamp in replacement generation");
        Reject(now, "Old generation despite identical frame and time");
        Reject(new(fresh.Left, now.Right), "Mixed generations");
        check(history.Associate(fresh, 134, 0) == replacement, "Fresh pair after reset");
    }
}
