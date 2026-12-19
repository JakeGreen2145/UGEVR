using System;
using Ugevr;

const double near = 0.5;
const double far = 12;
Check(0.5, MatchedDepth.Meters(0, near, far, false, 1));
Check(12, MatchedDepth.Meters(1, near, far, false, 1));
Check(12, MatchedDepth.Meters(0, near, far, true, 1));
Check(0.5, MatchedDepth.Meters(1, near, far, true, 1));
Check(1.5, MatchedDepth.Meters(3.0 / 23, near, far, true, 2));
Check(0.75, MatchedDepth.Meters(20.0 / 23, near, far, false, 4));
Reject<ArgumentOutOfRangeException>(() => MatchedDepth.Meters(float.NaN, near, far, true, 1));
Reject<ArgumentOutOfRangeException>(() => MatchedDepth.Meters(-0.1, near, far, true, 1));
Reject<ArgumentOutOfRangeException>(() => MatchedDepth.Meters(1.1, near, far, true, 1));
Reject<ArgumentOutOfRangeException>(() => MatchedDepth.Meters(0, 0, far, true, 1));
Reject<ArgumentOutOfRangeException>(() => MatchedDepth.Meters(0, far, near, true, 1));
Reject<ArgumentOutOfRangeException>(() => MatchedDepth.Meters(0, near, double.PositiveInfinity, true, 1));
Reject<ArgumentOutOfRangeException>(() => MatchedDepth.Meters(0, near, far, true, double.PositiveInfinity));
Reject<ArgumentOutOfRangeException>(() => MatchedDepth.Meters(0, near, far, true, 0));
MatchedDepth.CheckFrame(1, 1, 0, 0);
MatchedDepth.CheckFrame(2, 1, 1, 1);
MatchedDepth.CheckFrame(3, 2, 2, 1);
Reject<InvalidOperationException>(() => MatchedDepth.CheckFrame(0, 1, 0, 0));
Reject<InvalidOperationException>(() => MatchedDepth.CheckFrame(1, 0, 0, 0));
Reject<InvalidOperationException>(() => MatchedDepth.CheckFrame(2, 3, 2, 2));
Reject<InvalidOperationException>(() => MatchedDepth.CheckFrame(3, 1, 2, 2));
Console.WriteLine("Matched depth math and frame identity passed.");

static void Check(double expected, double actual)
{
    if (Math.Abs(expected - actual) > 1e-12) throw new Exception($"Expected {expected}, got {actual}");
}

static void Reject<T>(Action action) where T : Exception
{
    try { action(); }
    catch (T) { return; }
    throw new Exception($"Expected {typeof(T).Name}");
}
