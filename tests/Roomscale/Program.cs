using System;
using Ugevr;
using Ugevr.Roomscale;

static class Program
{
    static void Main()
    {
        var motion = new HorizontalRoomscale();
        var yaw = Orientation.Identity;
        var accepted = new Position(.5, .1, 0);
        int sweeps = 0;
        Func<Position, Position> motor = request => { ++sweeps; return accepted; };

        PhaseResult Step(ulong phase, double x, Transition transition = Transition.None)
            => motion.Step(phase, new Position(x, 1.8, 0), yaw, 2, transition, motor);

        Equal(Step(0, 0), PhaseStatus.Baseline, 0);
        PhaseResult partial = Step(1, 1);
        Equal(partial, PhaseStatus.Swept, -.5);
        Near(partial.Requested.X, 2);
        Near(partial.Requested.Y, 0);
        Near(partial.Accepted.Y, .1);
        Equal(Step(1, 8, Transition.Recenter), PhaseStatus.Duplicate, -.5);
        Equal(Step(0, 8), PhaseStatus.Duplicate, -.5);
        Equal(Step(2, 1), PhaseStatus.Stationary, -.5);
        Equal(motion.Step(3, new Position(1, 2.4, 0), yaw, 2, Transition.None, motor),
            PhaseStatus.Stationary, -.5);
        Equal(motion.Step(4, null, yaw, 2, Transition.None, motor), PhaseStatus.Untracked, -.5);
        Equal(Step(5, 3), PhaseStatus.Baseline, -.5);
        Equal(Step(6, double.NaN), PhaseStatus.Untracked, -.5);
        Equal(Step(7, 6), PhaseStatus.Baseline, -.5);
        Equal(Step(8, 7, Transition.Rebase), PhaseStatus.Baseline, -.5);
        yaw = Orientation.Yaw(Math.PI / 2);
        var turn = Step(9, 8);
        Equal(turn, PhaseStatus.Baseline, 0);
        Near(turn.ViewCorrection.Z, .5);
        accepted = new Position(0, 0, -.75);
        var turnedStep = Step(10, 8.5);
        Equal(turnedStep, PhaseStatus.Swept, 0);
        Near(turnedStep.Requested.Z, -1);
        Near(turnedStep.ViewCorrection.Z, 1.25);
        Equal(Step(11, 10, Transition.Recenter), PhaseStatus.Baseline, 0);
        Near(Step(12, 10).ViewCorrection.Z, 0);
        Equal(motion.Step(13, new Position(11, 0, 0), yaw, 1, Transition.None, motor),
            PhaseStatus.Baseline, 0);
        if (sweeps != 2) throw new Exception("Unexpected sweep count: " + sweeps);
        Console.WriteLine("Roomscale phase and reconciliation checks passed.");
    }

    static void Equal(PhaseResult result, PhaseStatus status, double correctionX)
    {
        if (result.Status != status) throw new Exception("Expected " + status + ", got " + result.Status);
        Near(result.ViewCorrection.X, correctionX);
        Near(result.ViewCorrection.Y, 0);
    }

    static void Near(double actual, double expected)
    {
        if (!(Math.Abs(actual - expected) < 1e-8)) throw new Exception("Expected " + expected + ", got " + actual);
    }
}
