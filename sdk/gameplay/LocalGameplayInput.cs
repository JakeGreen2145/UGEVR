using System;
using System.Runtime.CompilerServices;
using Ugevr;

namespace Ugevr.Gameplay
{
    public enum GameplayAim { Game, Head, LeftHand, RightHand, TwoHandLeftPrimary, TwoHandRightPrimary }
    public enum GameplayAimChange { None, TrackedSelected, GameSelected, TrackingLost, InputInterrupted }
    public enum GameplayMovement { Game, Head, LeftHand, RightHand }

    public struct OwnedGameplayTick
    {
        public object Recipient, PairedSource;
        public ulong Generation;
        public double Tick;
        public bool IsLocalGameplay;
        public bool AimToggleDown;
        public double Right, Forward, BodyYaw;
        public RigidPose GameMuzzle;
        public RigidPose? Head, LeftHand, RightHand;
    }

    public struct GameplayIntent
    {
        public double Right { get; internal set; }
        public double Forward { get; internal set; }
        public Position RayOrigin { get; internal set; }
        public Position RayDirection { get; internal set; }
        public GameplayAim EffectiveAim { get; internal set; }
        public GameplayAimChange AimChange { get; internal set; }
    }

    // One Unity-thread owner resolves a current post-filter sample for its own
    // recipient. The game owns the actual movement call, muzzle and shot action.
    public sealed class LocalGameplayInput : IDisposable
    {
        static readonly Position ForwardAxis = new Position(0, 0, 1);
        sealed class RecipientAdmission
        {
            internal ulong Generation;
            internal bool Active;
        }

        static readonly ConditionalWeakTable<object, RecipientAdmission> Admissions =
            new ConditionalWeakTable<object, RecipientAdmission>();
        readonly object recipient, source;
        readonly RecipientAdmission admission;
        readonly ulong generation;
        readonly GameplayAim aim;
        readonly bool enableAimToggle;
        readonly double aimHalfLifeSeconds;
        readonly Position controllerForward;
        GameplayAim previousAim;
        Position previousDirection;
        double? contactAzimuth;
        readonly MovementConversion movement;
        MovementSample movementSample;
        double lastTick = -1;
        bool disposed, trackedAim, toggleArmed, interrupted;

        public LocalGameplayInput(object localRecipient, object pairedSource, ulong generation,
            GameplayAim aim = GameplayAim.Game, GameplayMovement movement = GameplayMovement.Game)
            : this(localRecipient, pairedSource, generation, aim, movement, false) { }

        public LocalGameplayInput(object localRecipient, object pairedSource, ulong generation,
            GameplayAim aim, GameplayMovement movement, bool enableAimToggle)
            : this(localRecipient, pairedSource, generation, aim, movement, enableAimToggle, 0, 0) { }

        // For nonzero half-life both tick values must be monotonic seconds.
        public LocalGameplayInput(object localRecipient, object pairedSource, ulong generation,
            GameplayAim aim, GameplayMovement movement, bool enableAimToggle,
            double aimHalfLifeSeconds, double controllerPitchDegrees)
        {
            recipient = localRecipient ?? throw new ArgumentNullException(nameof(localRecipient));
            source = pairedSource ?? throw new ArgumentNullException(nameof(pairedSource));
            if (generation == 0) throw new ArgumentOutOfRangeException(nameof(generation));
            if (!Enum.IsDefined(typeof(GameplayAim), aim)) throw new ArgumentOutOfRangeException(nameof(aim));
            if (enableAimToggle && aim == GameplayAim.Game) throw new ArgumentException("A toggle requires a configured tracked aim method.", nameof(aim));
            if (!Finite(aimHalfLifeSeconds) || aimHalfLifeSeconds < 0)
                throw new ArgumentOutOfRangeException(nameof(aimHalfLifeSeconds));
            if (!(Math.Abs(controllerPitchDegrees) <= 90))
                throw new ArgumentOutOfRangeException(nameof(controllerPitchDegrees));
            this.aimHalfLifeSeconds = aimHalfLifeSeconds;
            double pitch = controllerPitchDegrees * Math.PI / 180;
            controllerForward = new Position(0, Math.Sin(pitch), Math.Cos(pitch));
            this.generation = generation;
            this.aim = aim;
            this.enableAimToggle = enableAimToggle;
            this.movement = new MovementConversion(recipient, Reference(movement), () => movementSample);
            admission = Admissions.GetValue(recipient, _ => new RecipientAdmission());
            if (admission.Active)
                throw new InvalidOperationException("This recipient already has a gameplay input owner.");
            if (generation <= admission.Generation)
                throw new InvalidOperationException("A replacement gameplay input owner requires a newer admission generation.");
            admission.Generation = generation;
            admission.Active = true;
        }

        public bool TryConsume(object actualRecipient, double consumerTick, OwnedGameplayTick sample, out GameplayIntent intent)
        {
            intent = default(GameplayIntent);
            if (disposed || !ReferenceEquals(recipient, actualRecipient)
                || !ReferenceEquals(recipient, sample.Recipient) || !ReferenceEquals(source, sample.PairedSource)
                || sample.Generation != generation || !Finite(consumerTick) || consumerTick < 0 || consumerTick <= lastTick)
                return false;
            if (sample.Tick != consumerTick || (!enableAimToggle && !sample.IsLocalGameplay))
            {
                contactAzimuth = null;
                previousAim = GameplayAim.Game;
                if (enableAimToggle)
                {
                    lastTick = consumerTick;
                    CancelAimToggle();
                }
                return false;
            }
            double elapsed = consumerTick - lastTick;
            lastTick = consumerTick;
            if (!sample.IsLocalGameplay || !Stick(sample.Right) || !Stick(sample.Forward) || !WorldPosition(sample.GameMuzzle.Position)
                || !ValidRotation(sample.GameMuzzle.Rotation))
            {
                CancelAimToggle();
                return false;
            }

            movementSample = new MovementSample
            {
                Recipient = recipient, IsLocal = true, Context = StickContext.Gameplay,
                Generation = generation, Tick = consumerTick, Body = sample.BodyYaw,
                Head = Heading(sample.Head), LeftHand = Heading(sample.LeftHand), RightHand = Heading(sample.RightHand)
            };
            double right = sample.Right, forward = sample.Forward;
            movement.Apply(generation, consumerTick, ref right, ref forward);
            intent.Right = right;
            intent.Forward = forward;
            intent.RayOrigin = sample.GameMuzzle.Position;
            intent.RayDirection = sample.GameMuzzle.Rotation.Rotate(ForwardAxis);
            intent.EffectiveAim = GameplayAim.Game;
            bool pairTracked = (aim == GameplayAim.TwoHandLeftPrimary || aim == GameplayAim.TwoHandRightPrimary)
                && ValidPose(sample.LeftHand) && ValidPose(sample.RightHand);
            if (enableAimToggle) ResolveAimToggle(sample, pairTracked, ref intent);
            else ResolveAim(sample, ref intent);
            if (intent.EffectiveAim != aim) contactAzimuth = null;
            if (aimHalfLifeSeconds > 0)
            {
                // A close pass changes the effective ray, but neither pose was
                // lost. Keep smoothing through the pass, never through loss.
                GameplayAim historyAim = pairTracked && intent.EffectiveAim != GameplayAim.Game ? aim : intent.EffectiveAim;
                if (historyAim != GameplayAim.Game && previousAim == historyAim)
                    intent.RayDirection = Interpolate(previousDirection, intent.RayDirection,
                        1 - Math.Pow(.5, elapsed / aimHalfLifeSeconds));
                previousDirection = intent.RayDirection;
                previousAim = historyAim;
            }
            return true;
        }

        static double Dot(Position a, Position b) => a.X*b.X + a.Y*b.Y + a.Z*b.Z;

        // Follow the short arc at a frame-rate independent fraction of the
        // remaining angle. Opposite rays have no unique turning plane.
        static Position Interpolate(Position from, Position to, double fraction)
        {
            if (fraction >= 1) return to;
            double cosine = Dot(from, to);
            Position tangent = to - from * cosine;
            double sine = Math.Sqrt(Dot(tangent, tangent));
            double angle = Math.Atan2(sine, cosine) * fraction;
            if (sine < 1e-10)
            {
                if (cosine > 0) return to;
                Position axis = Math.Abs(from.X) < .9 ? new Position(1, 0, 0) : ForwardAxis;
                tangent = axis - from * Dot(axis, from);
                sine = Math.Sqrt(Dot(tangent, tangent));
            }
            Position result = from * Math.Cos(angle) + tangent * (Math.Sin(angle) / sine);
            return result * (1 / Math.Sqrt(Dot(result, result)));
        }

        void ResolveAimToggle(OwnedGameplayTick sample, bool pairTracked, ref GameplayIntent intent)
        {
            var candidate = intent;
            ResolveAim(sample, ref candidate);
            if (interrupted)
            {
                interrupted = false;
                intent.AimChange = GameplayAimChange.InputInterrupted;
            }
            if (candidate.EffectiveAim != aim && !(trackedAim && pairTracked))
            {
                if (trackedAim) intent.AimChange = GameplayAimChange.TrackingLost;
                trackedAim = toggleArmed = false;
                return;
            }
            if (!sample.AimToggleDown) toggleArmed = true;
            else if (toggleArmed)
            {
                toggleArmed = false;
                trackedAim = !trackedAim;
                intent.AimChange = trackedAim ? GameplayAimChange.TrackedSelected : GameplayAimChange.GameSelected;
            }
            if (trackedAim)
            {
                intent.RayDirection = candidate.RayDirection;
                intent.EffectiveAim = candidate.EffectiveAim;
            }
        }

        // The recipient calls this on ownership or context loss when no new
        // sample can arrive. It still owns whether it applies an intent.
        public void CancelAimToggle()
        {
            contactAzimuth = null;
            previousAim = GameplayAim.Game;
            if (!enableAimToggle || disposed) return;
            interrupted |= trackedAim;
            trackedAim = toggleArmed = false;
        }

        void ResolveAim(OwnedGameplayTick sample, ref GameplayIntent intent)
        {
            if (aim == GameplayAim.Game) return;
            if (aim == GameplayAim.Head)
            {
                ApplyPose(sample.Head, GameplayAim.Head, ref intent);
                return;
            }

            bool left = aim == GameplayAim.LeftHand || aim == GameplayAim.TwoHandLeftPrimary;
            RigidPose? primary = left ? sample.LeftHand : sample.RightHand;
            if (!ApplyPose(primary, left ? GameplayAim.LeftHand : GameplayAim.RightHand, ref intent)) return;
            if (aim == GameplayAim.LeftHand || aim == GameplayAim.RightHand) return;
            RigidPose? support = left ? sample.RightHand : sample.LeftHand;
            if (!ValidPose(support)) return;
            Position baseline = support.Value.Position - primary.Value.Position;
            double span = Math.Sqrt(baseline.X * baseline.X + baseline.Y * baseline.Y + baseline.Z * baseline.Z);
            // At contact the line between the hands is undefined. Restore its
            // influence gradually on either side, with zero slope at both ends.
            const double contact = .05, full = .15;
            if (span <= contact) return;
            Position line = baseline * (1 / span);
            if (span >= full)
            {
                contactAzimuth = null;
                intent.RayDirection = line;
            }
            else
            {
                double t = (span - contact) / (full - contact);
                intent.RayDirection = BlendSupport(primary.Value.Rotation, intent.RayDirection, line, t*t*(3 - 2*t));
            }
            intent.EffectiveAim = aim;
        }

        Position BlendSupport(Orientation primary, Position forward, Position line, double weight)
        {
            // Near the backward pole, tiny noise can reverse the shortest arc.
            // Carry its turning plane in the pitched controller's local basis.
            Position right = primary.Rotate(new Position(1, 0, 0));
            Position up = primary.Rotate(new Position(0, controllerForward.Z, -controllerForward.Y));
            double x = Dot(line, right), y = Dot(line, up), z = Dot(line, forward);
            double azimuth = Math.Atan2(y, x);
            if (z >= -.98)
            {
                contactAzimuth = azimuth;
                return Interpolate(forward, line, weight);
            }

            // Lock within about 2.5 degrees of the pole. Widen the allowed
            // turn to a full half-circle as the support leaves the cone.
            double previous = contactAzimuth ?? 0;
            double limit = Math.PI * Math.Max(0, (z + .999) / .019);
            double delta = Math.IEEERemainder(azimuth - previous, 2 * Math.PI);
            double turn = previous + Math.Max(-limit, Math.Min(limit, delta));
            contactAzimuth = Math.IEEERemainder(turn, 2 * Math.PI);
            Position tangent = right * Math.Cos(turn) + up * Math.Sin(turn);
            double half = .5 * Math.Acos(Math.Max(-1, z));
            Position middle = forward * Math.Cos(half) + tangent * Math.Sin(half);
            // Both endpoints remain exact even while the plane is locked.
            return weight <= .5 ? Interpolate(forward, middle, weight * 2)
                                : Interpolate(middle, line, weight * 2 - 1);
        }

        bool ApplyPose(RigidPose? pose, GameplayAim effective, ref GameplayIntent intent)
        {
            if (!ValidPose(pose)) return false;
            intent.RayDirection = pose.Value.Rotation.Rotate(effective == GameplayAim.Head ? ForwardAxis : controllerForward);
            intent.EffectiveAim = effective;
            return true;
        }

        static double? Heading(RigidPose? pose)
        {
            if (!ValidPose(pose)) return null;
            Position heading = TrackingMath.Upright(pose.Value.Rotation).Rotate(ForwardAxis);
            return Math.Atan2(heading.X, heading.Z) * (180 / Math.PI);
        }

        static bool ValidRotation(Orientation q)
        {
            double lengthSquared = q.X * q.X + q.Y * q.Y + q.Z * q.Z + q.W * q.W;
            return Math.Abs(lengthSquared - 1) < 1e-5;
        }

        static bool ValidPose(RigidPose? pose) => pose.HasValue && WorldPosition(pose.Value.Position)
            && ValidRotation(pose.Value.Rotation);

        static MovementReference Reference(GameplayMovement movement)
        {
            switch (movement)
            {
                case GameplayMovement.Game: return MovementReference.Game;
                case GameplayMovement.Head: return MovementReference.Head;
                case GameplayMovement.LeftHand: return MovementReference.LeftHand;
                case GameplayMovement.RightHand: return MovementReference.RightHand;
                default: throw new ArgumentOutOfRangeException(nameof(movement));
            }
        }

        static bool WorldPosition(Position p) => Math.Abs(p.X) <= float.MaxValue
            && Math.Abs(p.Y) <= float.MaxValue && Math.Abs(p.Z) <= float.MaxValue;
        static bool Stick(double value) => Math.Abs(value) <= 1;
        static bool Finite(double value) => !double.IsNaN(value) && !double.IsInfinity(value);
        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            admission.Active = false;
        }
    }
}
