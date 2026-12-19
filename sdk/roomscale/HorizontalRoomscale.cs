using System;
using Ugevr;

namespace Ugevr.Roomscale
{
    public enum Transition { None, Rebase, Recenter }
    public enum PhaseStatus { Duplicate, Untracked, Baseline, Stationary, Swept }

    public struct PhaseResult
    {
        public PhaseStatus Status { get; internal set; }
        public Position Requested { get; internal set; }
        public Position Accepted { get; internal set; }
        public Position ViewCorrection { get; internal set; }
    }

    // One instance per explicitly bound movement owner. The caller supplies the
    // same upright anchor/origin basis and units used to compose its tracked view.
    internal sealed class HorizontalRoomscale
    {
        const double MinNormalUnityFloat = 1.1754943508222875e-38;
        Position previous, consumed;
        Orientation basis = Orientation.Identity;
        double scale = 1;
        ulong lastPhase;
        bool hasPhase, hasSample;

        public PhaseResult Step(ulong phase, Position? trackedHead, Orientation viewBasis,
            double unitsPerMeter, Transition transition, Func<Position, Position> sweep)
        {
            if (hasPhase && phase <= lastPhase) return Result(PhaseStatus.Duplicate);
            if (!(unitsPerMeter >= MinNormalUnityFloat && unitsPerMeter <= float.MaxValue))
                throw new ArgumentOutOfRangeException(nameof(unitsPerMeter));
            if (transition < Transition.None || transition > Transition.Recenter)
                throw new ArgumentOutOfRangeException(nameof(transition));

            Orientation nextBasis = TrackingMath.Upright(viewBasis);
            Position oldForward = basis.Rotate(new Position(0, 0, 1));
            Position newForward = nextBasis.Rotate(new Position(0, 0, 1));
            bool changedBasis = Math.Abs(oldForward.X - newForward.X) > 1e-7
                || Math.Abs(oldForward.Z - newForward.Z) > 1e-7 || scale != unitsPerMeter;
            basis = nextBasis;
            scale = unitsPerMeter;
            hasPhase = true;
            lastPhase = phase;
            if (transition != Transition.None || changedBasis) hasSample = false;
            if (transition == Transition.Recenter) consumed = default(Position);
            // A new scale or basis can make prior compensation unrepresentable.
            // Refuse the phase before touching the Unity body in that case.
            if (changedBasis && transition != Transition.Recenter) ViewCorrection();
            if (!trackedHead.HasValue || !Finite(trackedHead.Value))
            {
                hasSample = false;
                return Result(PhaseStatus.Untracked);
            }

            Position head = Horizontal(trackedHead.Value);
            Position delta = head - previous;
            previous = head;
            if (!hasSample)
            {
                hasSample = true;
                return Result(PhaseStatus.Baseline);
            }
            if (delta.X == 0 && delta.Z == 0) return Result(PhaseStatus.Stationary);

            // Advance the sample before sweeping. Rejected displacement never
            // becomes input to a later phase, even if the obstruction is removed.
            Position request = basis.Rotate(delta * scale);
            if (!UnityPosition(request))
                throw new ArgumentOutOfRangeException(nameof(trackedHead), "Roomscale request exceeds Unity position range.");
            Position accepted = sweep(request);
            if (!UnityPosition(accepted))
                throw new InvalidOperationException("Roomscale sweep produced invalid accepted displacement.");
            Position local = basis.Inverse().Rotate(Horizontal(accepted));
            consumed += new Position(local.X / scale, 0, local.Z / scale);
            if (!Finite(consumed))
                throw new InvalidOperationException("Roomscale accumulated displacement is nonfinite.");
            var result = Result(PhaseStatus.Swept);
            result.Requested = request;
            result.Accepted = accepted;
            return result;
        }

        PhaseResult Result(PhaseStatus status) => new PhaseResult
        {
            Status = status,
            ViewCorrection = ViewCorrection()
        };

        Position ViewCorrection()
        {
            Position correction = basis.Rotate(consumed * -scale);
            if (!UnityPosition(correction))
                throw new InvalidOperationException("Roomscale view correction exceeds Unity position range.");
            return correction;
        }

        static Position Horizontal(Position position) => new Position(position.X, 0, position.Z);
        static bool UnityPosition(Position value) => Math.Abs(value.X) <= float.MaxValue
            && Math.Abs(value.Y) <= float.MaxValue && Math.Abs(value.Z) <= float.MaxValue;
        static bool Finite(Position value) => Finite(value.X) && Finite(value.Y) && Finite(value.Z);
        static bool Finite(double value) => !double.IsNaN(value) && !double.IsInfinity(value);
    }
}
