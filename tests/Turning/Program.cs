using System;
using Ugevr;
using Ugevr.Roomscale;
using Ugevr.Turning;

static class Program
{
    static readonly TurnBinding Local = new TurnBinding(new object(), new object(), 1);

    sealed class Motor : ITurnMotor
    {
        public Position BodyPosition { get; private set; }
        public double BodyYawRadians { get; private set; }
        public Position ComposedHeadPosition => ReadHead != null ? ReadHead() :
            BodyPosition + Anchor + ViewCorrection +
            new Position(Math.Cos(BodyYawRadians), 1.7, -Math.Sin(BodyYawRadians));
        public Func<Position> ReadHead;
        public Position Anchor;
        public Position ViewCorrection;
        public double SweepFraction = 1;
        public double YawFraction = 1;
        public int YawCalls, SweepCalls, AnchorWrites, ContactInvalidations, RoomscaleSweeps;
        readonly HorizontalRoomscale roomscale = new HorizontalRoomscale();

        public void ApplyYaw(double radians)
        {
            YawCalls++;
            BodyYawRadians += radians * YawFraction;
        }

        public void SweepPivot(Position displacement)
        {
            SweepCalls++;
            BodyPosition += displacement * SweepFraction;
        }

        public void TranslateTrackingAnchor(Position displacement)
        {
            AnchorWrites++;
            Anchor += displacement;
        }

        public void RebaseRoomscaleAndInvalidateContact(ulong tick)
        {
            Phase(tick, 1, Transition.Rebase);
            ContactInvalidations++;
        }

        public void Phase(ulong tick, double trackX, Transition transition)
        {
            ViewCorrection = roomscale.Step(tick, new Position(trackX, 0, 0), Orientation.Yaw(BodyYawRadians),
                1, transition, request =>
                {
                    RoomscaleSweeps++;
                    return request;
                }).ViewCorrection;
        }
    }

    static void Main()
    {
        Pivot(1, 1);
        Pivot(0, 0.5);
        AdmissionAndSnap();
        InvalidMotorGeometry();
        Console.WriteLine("Turning consumer checks passed.");
    }

    static void InvalidMotorGeometry()
    {
        var turn = new LocalTurning();
        var motor = new Motor { ReadHead = () => new Position(double.NaN, 0, 0) };
        Step(turn, motor, 1, 0);
        Check(Step(turn, motor, 2, 1).Status == TurnStatus.Unavailable, "invalid initial observation");
        Check(motor.YawCalls == 0 && motor.SweepCalls == 0 && motor.AnchorWrites == 0,
            "invalid initial observation permits no writes");
        motor.ReadHead = null;
        Check(Step(turn, motor, 3, 1).Status == TurnStatus.WaitingForNeutral, "invalid initial state disarms");

        Step(turn, motor, 4, 0);
        motor.ReadHead = () => new Position(motor.YawCalls == 0 ? float.MaxValue : -float.MaxValue, 0, 0);
        ExpectMotorFault(() => Step(turn, motor, 5, 1));
        Check(motor.YawCalls == 1 && motor.SweepCalls == 0 && motor.AnchorWrites == 0,
            "overflowed pivot stopped before sweep");
        motor.ReadHead = null;
        Check(Step(turn, motor, 6, 1).Status == TurnStatus.WaitingForNeutral, "motor fault disarms");

        Step(turn, motor, 7, 0);
        motor.ReadHead = () => motor.ContactInvalidations == 0
            ? new Position(motor.YawCalls == 1 ? 1 : 0, 0, 0)
            : new Position(0, double.PositiveInfinity, 0);
        ExpectMotorFault(() => Step(turn, motor, 8, 1));
        Check(motor.SweepCalls == 1 && motor.ContactInvalidations == 1 && motor.AnchorWrites == 0,
            "invalid post-rebase head stopped before anchor write");
        motor.ReadHead = null;
        Check(Step(turn, motor, 9, 1).Status == TurnStatus.WaitingForNeutral, "no held retry after rebase fault");
    }

    static void ExpectMotorFault(Action step)
    {
        try
        {
            step();
        }
        catch (InvalidOperationException error) when (error.Message.Contains("Retire the binding"))
        {
            return;
        }
        throw new InvalidOperationException("Expected an explicit turning motor fault.");
    }

    static void Pivot(double sweepFraction, double yawFraction)
    {
        var turn = new LocalTurning();
        var motor = new Motor { SweepFraction = sweepFraction, YawFraction = yawFraction };
        motor.Phase(0, 0.25, Transition.None);
        motor.Phase(1, 0.5, Transition.None);
        Position initialViewCorrection = motor.ViewCorrection;
        Position head = motor.ComposedHeadPosition;
        Step(turn, motor, 1, 0);
        TurnResult result = Step(turn, motor, 2, 1);
        double yaw = Math.PI / 2 * yawFraction;
        var expectedPivot = new Position(1 - Math.Cos(yaw), 0, Math.Sin(yaw));
        Check(result.Status == TurnStatus.Applied, "fresh smooth turn");
        Near(motor.BodyYawRadians, yaw);
        Near(result.AcceptedYaw, yaw);
        Near(result.RequestedPivot, expectedPivot);
        Near(motor.BodyPosition, expectedPivot * sweepFraction);
        Near(result.AcceptedPivot, motor.BodyPosition);
        Near(motor.Anchor, expectedPivot * (1 - sweepFraction) + initialViewCorrection - motor.ViewCorrection);
        Near(motor.ComposedHeadPosition, head);
        Check(motor.YawCalls == 1 && motor.SweepCalls == 1 && motor.ContactInvalidations == 1,
            "one actual yaw, sweep and contact invalidation");
        motor.Phase(3, 1, Transition.None);
        Check(motor.RoomscaleSweeps == 1, "turn rebase prevents next-phase roomscale replay");
        Step(turn, motor, 3, 0.5);
        Near(motor.BodyYawRadians, yaw * 1.5);
        Near(motor.ComposedHeadPosition, head);
    }

    static void AdmissionAndSnap()
    {
        var turn = new LocalTurning(TurnMode.Snap);
        var motor = new Motor();
        Check(!LocalTurning.OwnsTurn(false, true, Local), "game owns default route");
        Check(!LocalTurning.OwnsTurn(true, false, Local), "game owns remote route");
        Check(Step(turn, motor, 1, 1, verifiedLocal: false).Status == TurnStatus.GameOwned,
            "remote phase refused");
        Check(motor.YawCalls == 0 && motor.SweepCalls == 0, "remote unchanged");
        Check(Step(turn, motor, 2, 1).Status == TurnStatus.WaitingForNeutral, "initial hold");
        Step(turn, motor, 3, 0);
        Check(Step(turn, motor, 4, 0.6).Status == TurnStatus.Idle, "below snap engage");
        Check(Step(turn, motor, 5, 0.8).Status == TurnStatus.Applied, "snap engage");
        Check(Step(turn, motor, 5, 0).Status == TurnStatus.Duplicate, "duplicate neutral refused");
        Check(Step(turn, motor, 4, 0).Status == TurnStatus.Duplicate, "out-of-order neutral refused");
        Check(Step(turn, motor, 6, -1).Status == TurnStatus.WaitingForNeutral, "held reversal refused");
        Step(turn, motor, 7, 0);
        Check(Step(turn, motor, 8, 1, sampleTick: 7).Status == TurnStatus.Unavailable, "stale input");
        Check(Step(turn, motor, 9, 1).Status == TurnStatus.WaitingForNeutral, "stale rearm");
        Step(turn, motor, 10, 0);
        Check(Step(turn, motor, 11, 1, tracked: false).Status == TurnStatus.Unavailable, "tracking loss");
        Check(Step(turn, motor, 12, 1).Status == TurnStatus.WaitingForNeutral, "tracking rearm");
        Step(turn, motor, 13, 0);
        var rebound = new TurnBinding(Local.Recipient, new object(), 2);
        Check(turn.Step(14, 1, true, true, rebound, new TurnSample(Local, 14, 0), true, motor)
            .Status == TurnStatus.Unavailable, "prior source neutral refused");
        Check(turn.Step(15, 1, true, true, rebound, new TurnSample(rebound, 15, 1), true, motor)
            .Status == TurnStatus.WaitingForNeutral, "new source hold refused");
        turn.Step(16, 1, true, true, rebound, new TurnSample(rebound, 16, 0), true, motor);
        turn.Step(17, 1, true, true, rebound, new TurnSample(rebound, 17, -1), true, motor);
        Check(motor.YawCalls == 2, "one snap per neutral crossing");
        Near(motor.BodyYawRadians, 0);
    }

    static TurnResult Step(LocalTurning turn, Motor motor, ulong tick, double axis,
        bool verifiedLocal = true, bool tracked = true, ulong? sampleTick = null) =>
        turn.Step(tick, 1, true, verifiedLocal, Local, new TurnSample(Local, sampleTick ?? tick, axis), tracked, motor);

    static void Near(Position actual, Position expected)
    {
        Near(actual.X, expected.X);
        Near(actual.Y, expected.Y);
        Near(actual.Z, expected.Z);
    }

    static void Near(double actual, double expected) =>
        Check(Math.Abs(actual - expected) < 1e-9, $"expected {expected}, got {actual}");

    static void Check(bool success, string context)
    {
        if (!success) throw new InvalidOperationException(context);
    }
}
