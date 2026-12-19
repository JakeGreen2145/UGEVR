using System;

namespace Ugevr
{
    internal enum StereoCadence { Sequential, Alternating }

    internal struct EyeCapture
    {
        internal readonly long Generation, PoseTicks, ImageTicks;
        internal readonly int Eye, Frame;

        internal EyeCapture(long generation, int eye, int frame, long poseTicks, long imageTicks)
        {
            Generation = generation;
            Eye = eye;
            Frame = frame;
            PoseTicks = poseTicks;
            ImageTicks = imageTicks;
        }
    }

    // Metadata only. It cannot be passed to a runtime's synchronous submission API.
    internal struct StereoMirrorFrame
    {
        internal readonly StereoCadence Cadence;
        internal readonly EyeCapture Left, Right;
        internal readonly int SelectedEye, DisplayFrame;
        internal long PoseSkewTicks { get { return Math.Abs(Left.PoseTicks - Right.PoseTicks); } }
        internal long ImageSkewTicks { get { return Math.Abs(Left.ImageTicks - Right.ImageTicks); } }

        internal StereoMirrorFrame(StereoCadence cadence, EyeCapture left, EyeCapture right, int eye, int frame)
        {
            Cadence = cadence;
            Left = left;
            Right = right;
            SelectedEye = eye;
            DisplayFrame = frame;
        }
    }

    internal sealed class StereoCaptureHistory
    {
        readonly EyeCapture[] captures = new EyeCapture[2];
        int next, lastFrame = -1;
        long lastImage;
        StereoCadence previous;

        internal long Generation { get; private set; }

        void RetireEyes()
        {
            Generation = checked(Generation + 1);
            Array.Clear(captures, 0, captures.Length);
            next = 0;
        }

        internal void Reset()
        {
            RetireEyes();
            lastImage = 0;
            lastFrame = -1;
        }

        internal StereoMirrorFrame? Capture(StereoCadence cadence, int frame, int selectedEye,
            Func<int, EyeCapture> render, Func<long> clock, long maxAgeTicks)
        {
            try
            {
                if (Generation == 0 || (cadence != StereoCadence.Sequential && cadence != StereoCadence.Alternating) ||
                    selectedEye < 0 || selectedEye > 1 || frame < 0 || maxAgeTicks <= 0 ||
                    (lastFrame >= 0 && frame - lastFrame != 1))
                    throw new InvalidOperationException("Invalid stereo capture sequence");

                // The desktop owner normally resets when replacing targets.
                // A cadence-only change must also invalidate retained eyes,
                // without letting a direct caller rewind the frame or clock.
                if (lastFrame >= 0 && previous != cadence) RetireEyes();
                previous = cadence;
                if (cadence == StereoCadence.Alternating)
                {
                    Record(next, frame, render(next));
                    next = 1 - next;
                }
                else
                {
                    Record(0, frame, render(0));
                    Record(1, frame, render(1), true);
                }
                lastFrame = frame;

                long now = clock();
                for (int i = 0; i < captures.Length; i++)
                {
                    var capture = captures[i];
                    if (capture.Generation == 0) continue;
                    if (now < capture.ImageTicks || now - capture.PoseTicks > maxAgeTicks)
                        throw new InvalidOperationException("Expired stereo capture");
                }
                if (captures[0].Generation == 0 || captures[1].Generation == 0) return null;
                return new StereoMirrorFrame(cadence, captures[0], captures[1], selectedEye, frame);
            }
            catch
            {
                Reset();
                throw;
            }
        }

        void Record(int eye, int frame, EyeCapture capture, bool sharedPose = false)
        {
            if (capture.Generation != Generation || capture.Eye != eye || capture.Frame != frame ||
                capture.PoseTicks <= 0 || (sharedPose ? capture.PoseTicks != captures[0].PoseTicks : capture.PoseTicks < lastImage) || capture.ImageTicks <= Math.Max(capture.PoseTicks, lastImage))
                throw new InvalidOperationException("Invalid eye capture provenance");
            captures[eye] = capture;
            lastImage = capture.ImageTicks;
        }
    }
}
