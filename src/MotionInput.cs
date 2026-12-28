using System;

namespace Ugevr
{
    // One admission gate per input owner. Operate on a copy so that a consumed
    // turn cannot also become a synthetic mouse or gamepad look command.
    internal sealed class MotionInput
    {
        internal readonly MotionSettings Settings;
        internal readonly NativeInputTwoHandedAimSolver Solver;
        internal Orientation TrackingToBody = Orientation.Identity;
        internal Position Move;
        internal Orientation MoveHeading = Orientation.Identity;

        internal void TransformAxes(ref double moveX, ref double moveY, ref double lookX)
        {
            if (Settings.Turn != "off") lookX = 0;
            if (Settings.Movement == "off") return;
            if (!Admitted || Settings.MoveSpeed > 0) { moveX = moveY = 0; return; }
            var mapped = MoveHeading.Rotate(new Position(moveX, 0, moveY));
            moveX = mapped.X;
            moveY = mapped.Z;
        }
        internal bool Admitted;
        internal NativeInputControllerPair Hands;
        bool armed;
        uint connected;

        internal MotionInput(MotionSettings settings)
        {
            Settings = settings;
            if (settings.TwoHanded)
                Solver = new NativeInputTwoHandedAimSolver(true, settings.Left
                    ? NativeInputTwoHandedAimConfig.DefaultLeftHanded()
                    : NativeInputTwoHandedAimConfig.DefaultRightHanded());
        }

        internal void Suspend()
        {
            armed = Admitted = false;
            Hands = default(NativeInputControllerPair);
            Move = default(Position);
            if (Solver != null) Solver.Reset();
        }

        static bool Neutral(NativeInputHandState hand)
        {
            return hand.Connected == 0 || (hand.ThumbstickX * hand.ThumbstickX +
                hand.ThumbstickY * hand.ThumbstickY <= .0225f && hand.Trigger <= .1f &&
                hand.Grip <= .1f && hand.Buttons == 0);
        }

        internal bool Route(ref NativeInputControllerPair pair, NativeInputSixDofSnapshot poses)
        {
            Move = default(Position);
            uint devices = (pair.Left.Connected != 0 ? 1u : 0u) | (pair.Right.Connected != 0 ? 2u : 0u);
            if (devices != connected) Suspend();
            connected = devices;
            var reference = Settings.Movement == "left" ? poses.LeftHand :
                Settings.Movement == "right" ? poses.RightHand : poses.Hmd;
            bool left = pair.Left.Connected != 0 && poses.LeftHand.IsTracked && poses.LeftHand.PoseValid;
            bool right = pair.Right.Connected != 0 && poses.RightHand.IsTracked && poses.RightHand.PoseValid;
            if (!poses.Hmd.PoseValid || !poses.Hmd.IsTracked || devices == 0 ||
                (!left && !right) || (Settings.Turn != "off" && !Settings.AutomaticTurn && !right) ||
                (Settings.Movement != "off" && !left) || (Settings.Movement == "right" && !right) ||
                (Settings.Aim != "off" && !(Settings.Left ? left : right)))
            {
                Suspend();
                return false;
            }
            if (!armed)
            {
                armed = Neutral(pair.Left) && Neutral(pair.Right);
                if (!armed) return false;
            }
            // Automatic turn must not block an explicitly selected left hand
            // or generate snaps from a connected but untracked right hand.
            if (Settings.AutomaticTurn && !right) pair.Right = default;
            Admitted = true;
            Hands = pair;
            if (Settings.Movement != "off")
            {
                var axis = new Position(pair.Left.ThumbstickX, 0, pair.Left.ThumbstickY);
                double length = Math.Sqrt(axis.X * axis.X + axis.Z * axis.Z);
                if (length > 1) axis = axis * (1 / length);
                MoveHeading = Settings.Movement == "body" ? Orientation.Identity
                    : TrackingMath.Upright(TrackingToBody * Pose(reference).Rotation);
                axis = MoveHeading.Rotate(axis);
                pair.Left.ThumbstickX = (float)axis.X;
                pair.Left.ThumbstickY = (float)axis.Z;
                if (Settings.MoveSpeed > 0)
                {
                    if (length > .15) Move = axis * ((1 - .15 / Math.Min(1, length)) / .85);
                    pair.Left.ThumbstickX = pair.Left.ThumbstickY = 0;
                }
            }
            if (Settings.Turn != "off") pair.Right.ThumbstickX = 0;
            return true;
        }

        // OpenVR matrices and OpenXR LOCAL poses are right-handed. Convert once,
        // before two-hand solving in metres, then use the exact stereo origin.
        internal static RigidPose Pose(NativeInputHandPose hand)
        {
            var p = hand.Position;
            var q = hand.Rotation;
            return new RigidPose(new Position(p.X, p.Y, -p.Z), new Orientation(-q.X, -q.Y, q.Z, q.W));
        }

        internal static NativeInputHandPose Hand(RigidPose pose)
        {
            var p = pose.Position;
            var q = pose.Rotation;
            return new NativeInputHandPose { IsTracked = true, PoseValid = true,
                Position = new NativeInputVec3((float)p.X, (float)p.Y, (float)p.Z),
                Rotation = new NativeInputQuat((float)q.X, (float)q.Y, (float)q.Z, (float)q.W) };
        }

        internal bool Aim(NativeInputSixDofSnapshot poses, RigidPose anchor, TrackingOrigin origin,
            double scale, bool tilt, out RigidPose world)
        {
            world = default(RigidPose);
            if (!Admitted || Settings.Aim == "off") return false;
            var dominant = Settings.Left ? poses.LeftHand : poses.RightHand;
            var support = Settings.Left ? poses.RightHand : poses.LeftHand;
            if (!dominant.PoseValid || !dominant.IsTracked) return false;
            var tracked = Pose(dominant);
            if (Solver != null && connected == 3 && support.PoseValid && support.IsTracked)
            {
                var first = Hand(tracked);
                var second = Hand(Pose(support));
                NativeInputHandPose solved;
                bool two;
                if (Solver.SolveHands(ref first, ref second, out solved, out two) && two)
                {
                    var q = solved.Rotation;
                    tracked.Rotation = new Orientation(q.X, q.Y, q.Z, q.W);
                }
            }
            world = TrackingMath.ComposeEye(anchor, tracked, new RigidPose(default(Position), Orientation.Identity),
                origin, scale, tilt);
            return true;
        }
    }
}
