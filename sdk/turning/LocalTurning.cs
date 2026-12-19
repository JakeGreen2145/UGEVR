using System;

namespace Ugevr.Turning
{
    public enum TurnMode { Smooth, Snap }
    public enum TurnStatus { GameOwned, Duplicate, Unavailable, WaitingForNeutral, Idle, Applied }

    public struct TurnBinding
    {
        public object Recipient { get; }
        public object Source { get; }
        public ulong Generation { get; }

        public TurnBinding(object recipient, object source, ulong generation)
        {
            Recipient = recipient;
            Source = source;
            Generation = generation;
        }

        internal bool Valid => Recipient != null && Source != null;
        internal bool Matches(TurnBinding other) => ReferenceEquals(Recipient, other.Recipient)
            && ReferenceEquals(Source, other.Source) && Generation == other.Generation;
    }

    public struct TurnSample
    {
        public TurnBinding Binding { get; }
        public ulong Tick { get; }
        public double Axis { get; }

        public TurnSample(TurnBinding binding, ulong tick, double axis)
        {
            Binding = binding;
            Tick = tick;
            Axis = axis;
        }
    }

    // One synchronous game-owned movement phase. The host supplies the actual
    // transforms and keeps the same tracking sample throughout this transaction.
    public interface ITurnMotor
    {
        Position BodyPosition { get; }
        double BodyYawRadians { get; }
        Position ComposedHeadPosition { get; }
        void ApplyYaw(double radians);
        void SweepPivot(Position horizontalDisplacement);
        void TranslateTrackingAnchor(Position worldDisplacement);
        void RebaseRoomscaleAndInvalidateContact(ulong tick);
    }

    public struct TurnResult
    {
        public TurnStatus Status { get; internal set; }
        public double RequestedYaw { get; internal set; }
        public double AcceptedYaw { get; internal set; }
        public Position RequestedPivot { get; internal set; }
        public Position AcceptedPivot { get; internal set; }
        public Position AnchorCorrection { get; internal set; }
    }

    public sealed class LocalTurning
    {
        readonly TurnMode mode;
        readonly double smoothRate, snapAngle, neutral, engage;
        bool hasTick, armed;
        ulong lastTick;
        TurnBinding binding;

        public LocalTurning(TurnMode mode = TurnMode.Smooth, double smoothRadiansPerSecond = Math.PI / 2,
            double snapRadians = Math.PI / 6, double neutralThreshold = 0.2, double snapThreshold = 0.7)
        {
            if (mode != TurnMode.Smooth && mode != TurnMode.Snap)
                throw new ArgumentOutOfRangeException(nameof(mode));
            if (!(smoothRadiansPerSecond > 0 && smoothRadiansPerSecond < double.PositiveInfinity))
                throw new ArgumentOutOfRangeException(nameof(smoothRadiansPerSecond));
            if (!(snapRadians > 0 && snapRadians <= Math.PI))
                throw new ArgumentOutOfRangeException(nameof(snapRadians));
            if (!(neutralThreshold >= 0 && neutralThreshold < snapThreshold && snapThreshold <= 1))
                throw new ArgumentOutOfRangeException(nameof(snapThreshold));
            this.mode = mode;
            smoothRate = smoothRadiansPerSecond;
            snapAngle = snapRadians;
            neutral = neutralThreshold;
            engage = snapThreshold;
        }

        // A host must switch game input routing before calling Step. Only a verified
        // actual local owner may have its game turn suppressed.
        public static bool OwnsTurn(bool selected, bool verifiedLocalOwner, TurnBinding owner) =>
            selected && verifiedLocalOwner && owner.Valid;

        public TurnResult Step(ulong tick, double elapsedSeconds, bool selected, bool verifiedLocalOwner,
            TurnBinding owner, TurnSample? sample, bool tracked, ITurnMotor motor)
        {
            if (hasTick && tick <= lastTick) return Result(TurnStatus.Duplicate);
            hasTick = true;
            lastTick = tick;

            if (!OwnsTurn(selected, verifiedLocalOwner, owner))
            {
                armed = false;
                return Result(TurnStatus.GameOwned);
            }

            if (!binding.Matches(owner)) armed = false;
            binding = owner;
            if (!tracked || motor == null || !sample.HasValue || sample.Value.Tick != tick
                || !owner.Matches(sample.Value.Binding) || !(Math.Abs(sample.Value.Axis) <= 1)
                || !(elapsedSeconds > 0 && elapsedSeconds < double.PositiveInfinity))
            {
                armed = false;
                return Result(TurnStatus.Unavailable);
            }

            double axis = sample.Value.Axis;
            if (Math.Abs(axis) <= neutral)
            {
                armed = true;
                return Result(TurnStatus.Idle);
            }
            if (!armed) return Result(TurnStatus.WaitingForNeutral);
            if (mode == TurnMode.Snap && Math.Abs(axis) < engage) return Result(TurnStatus.Idle);

            double yaw = mode == TurnMode.Snap ? Math.Sign(axis) * snapAngle : axis * smoothRate * elapsedSeconds;
            if (double.IsInfinity(yaw))
            {
                armed = false;
                return Result(TurnStatus.Unavailable);
            }
            if (yaw == 0) return Result(TurnStatus.Idle);
            // If a host callback throws, a later held sample cannot retry the turn.
            armed = false;

            Position head = motor.ComposedHeadPosition;
            double beforeYaw = motor.BodyYawRadians;
            if (!UnityPosition(head) || !UnityPosition(motor.BodyPosition) || !Finite(beforeYaw))
                return Result(TurnStatus.Unavailable);

            motor.ApplyYaw(yaw);
            Position afterYawHead = motor.ComposedHeadPosition;
            RequireUnityPosition(afterYawHead);
            Position pivot = head - afterYawHead;
            pivot.Y = 0;
            Position beforeSweep = motor.BodyPosition;
            RequireUnityPosition(beforeSweep);
            RequireUnityPosition(pivot);
            RequireFinite(motor.BodyYawRadians - beforeYaw);
            if (pivot.X != 0 || pivot.Z != 0) motor.SweepPivot(pivot);
            Position afterSweep = motor.BodyPosition;
            Position acceptedPivot = afterSweep - beforeSweep;
            double deltaYaw = motor.BodyYawRadians - beforeYaw;
            RequireUnityPosition(afterSweep);
            RequireFinite(acceptedPivot);
            RequireFinite(deltaYaw);
            // Rebasing can rotate the existing roomscale view correction.
            motor.RebaseRoomscaleAndInvalidateContact(tick);
            Position rebasedHead = motor.ComposedHeadPosition;
            RequireUnityPosition(rebasedHead);
            Position correction = head - rebasedHead;
            RequireUnityPosition(correction);
            motor.TranslateTrackingAnchor(correction);
            armed = mode == TurnMode.Smooth;
            return new TurnResult
            {
                Status = TurnStatus.Applied,
                RequestedYaw = yaw,
                AcceptedYaw = Math.Atan2(Math.Sin(deltaYaw), Math.Cos(deltaYaw)),
                RequestedPivot = pivot,
                AcceptedPivot = acceptedPivot,
                AnchorCorrection = correction
            };
        }

        static bool Finite(double value) => !double.IsNaN(value) && !double.IsInfinity(value);
        static bool Finite(Position value) => Finite(value.X) && Finite(value.Y) && Finite(value.Z);
        static bool UnityPosition(Position value) => Math.Abs(value.X) <= float.MaxValue
            && Math.Abs(value.Y) <= float.MaxValue && Math.Abs(value.Z) <= float.MaxValue;

        static void RequireUnityPosition(Position value)
        {
            if (!UnityPosition(value)) throw InvalidMotorState();
        }

        static void RequireFinite(Position value)
        {
            if (!Finite(value)) throw InvalidMotorState();
        }

        static void RequireFinite(double value)
        {
            if (!Finite(value)) throw InvalidMotorState();
        }

        static InvalidOperationException InvalidMotorState() =>
            new InvalidOperationException("Turning motor produced invalid geometry after mutation. Retire the binding.");

        static TurnResult Result(TurnStatus status) => new TurnResult { Status = status };
    }
}
