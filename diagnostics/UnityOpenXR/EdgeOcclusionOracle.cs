using System;

// Independent of Unity cameras, matrices, transforms and the renderer's FOV conversion.
internal static class EdgeOcclusionOracle
{
    internal const int Size = 256;
    internal const int FirstRow = 120;
    internal const int RowStride = 8;
    internal const int ReadHeight = 2 * RowStride + 1;

    internal struct Sample
    {
        internal readonly int Frame, Updates, Polls, Input;

        internal Sample(int frame, int updates, int polls, int input)
        {
            Frame = frame;
            Updates = updates;
            Polls = polls;
            Input = input;
        }

        internal bool Valid { get { return Updates > 0 && Polls == Updates && Input == (Updates - 1) % 4; } }
    }

    internal static bool SameTick(Sample first, Sample second)
    {
        return first.Valid && second.Valid && first.Frame == second.Frame &&
            first.Updates == second.Updates && first.Polls == second.Polls && first.Input == second.Input;
    }

    internal static bool Advances(Sample before, Sample after)
    {
        return before.Valid && after.Valid && after.Frame > before.Frame &&
            after.Updates - before.Updates == after.Frame - before.Frame;
    }

    internal static byte Classify(byte red, byte green, byte blue)
    {
        if (blue > 1) return 3;
        if (red <= 1 && green <= 1) return 0;
        if (red >= 11 && red <= 13 && green <= 1) return 1;
        if (green >= 11 && green <= 13 && red <= 1) return 2;
        return 3;
    }

    internal static void CheckRow(int eye, int input, byte[] pixels)
    {
        if (eye < 0 || eye > 1 || input < 0 || input > 3 || pixels.Length != Size)
            throw new ArgumentException("Invalid occlusion sample");

        // The scripted loader supplies +/-32 mm, identity orientation and +/-45 degree FOV.
        // Project the authored world-space edges using similar triangles.
        double eyeX = eye == 0 ? -.032 : .032;
        double rearLeft = 128 + 128 * (.336 - eyeX) / .4;
        double rearRight = 128 + 128 * (.432 - eyeX) / .4;
        double frontLeft = 128 + 128 * (.185 + .0025 * input - eyeX) / .2;
        double frontRight = 128 + 128 * (.201 + .0025 * input - eyeX) / .2;
        // The native loader checks the white marker around x=88..167 on these rows.
        // The right quarter includes a black guard band before the nearest edge at x=225.
        for (int x = 3 * Size / 4; x < Size; ++x)
        {
            double center = x + .5;
            // Ignore only pixels immediately adjacent to raster edges.
            if (Math.Abs(center - rearLeft) < .6 || Math.Abs(center - rearRight) < .6 ||
                Math.Abs(center - frontLeft) < .6 || Math.Abs(center - frontRight) < .6) continue;
            byte expected = 0;
            if (center > frontLeft && center < frontRight) expected = 2;
            else if (center > rearLeft && center < rearRight) expected = 1;
            if (pixels[x] != expected)
                throw new InvalidOperationException("Occlusion eye " + eye + " input " + input +
                    " at " + x + " expected " + expected + " saw " + pixels[x]);
        }
    }
}
