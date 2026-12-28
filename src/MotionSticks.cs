using System;
using Valve.VR;

namespace Ugevr
{
    // A held grip makes that hand a spring-centered stick. This applies to
    // the owned device only, without assuming a player or world-space basis.
    internal sealed class MotionSticks
    {
        internal delegate void TransformAxes(bool reserved, ref double moveX, ref double moveY, ref double lookX);
        readonly TransformAxes transform;
        internal bool UsesGrip { get { return transform == null; } }

        internal MotionSticks(TransformAxes transform)
        {
            if (transform == null) throw new ArgumentNullException("transform");
            this.transform = transform;
        }

        const ulong Grip = 1UL << (int)EVRButtonId.k_EButton_Grip;
        const double Degrees = 180 / Math.PI;
        readonly bool move, look, invertLook;
        readonly double deadzone, fullScale;
        readonly Func<bool> panelOpen;
        Hand left, right;

        enum State { Ready, Active, Release }
        struct Hand
        {
            public State State;
            public double Yaw, Pitch, Time;
        }

        MotionSticks(bool move, bool look, double deadzone, double fullScale, bool invertLook, Func<bool> panelOpen)
        {
            this.move = move;
            this.look = look;
            this.deadzone = deadzone;
            this.fullScale = fullScale;
            this.invertLook = invertLook;
            this.panelOpen = panelOpen;
        }

        internal static MotionSticks Create(GamePreset game, GameplayRoute route, bool move, bool look,
            double deadzone, double fullScale, bool invertLook, Func<bool> panelOpen, bool nativeRoutingEnabled = false)
        {
            if (nativeRoutingEnabled || (!move && !look) || game == null || panelOpen == null ||
                route != (game.Firewatch ? GameplayRoute.Rewired : GameplayRoute.Gamepad) ||
                !(deadzone >= 1 && deadzone <= 15 && fullScale >= 10 && fullScale <= 60 && fullScale > deadzone))
                return null;
            return new MotionSticks(move, look, deadzone, fullScale, invertLook, panelOpen);
        }

        internal MotionSticks Fresh()
        {
            if (transform != null) return new MotionSticks(transform);
            return new MotionSticks(move, look, deadzone, fullScale, invertLook, panelOpen);
        }

        internal void Apply(double now, bool reserved, ulong leftPressed, HmdVector3_t leftForward,
            ulong rightPressed, HmdVector3_t rightForward, ref double moveX, ref double moveY,
            ref double lookX, ref double lookY)
        {
            if (transform != null)
            {
                transform(reserved, ref moveX, ref moveY, ref lookX);
                return;
            }
            bool blocked = reserved || panelOpen() || !Tracked(leftForward) || !Tracked(rightForward);
            if (move) Map(ref left, now, blocked, leftPressed, leftForward, -1, ref moveX, ref moveY);
            if (look) Map(ref right, now, blocked, rightPressed, rightForward, invertLook ? -1 : 1, ref lookX, ref lookY);
        }

        static bool Tracked(HmdVector3_t direction)
        {
            double squared = direction.v0 * direction.v0 + direction.v1 * direction.v1 + direction.v2 * direction.v2;
            return Math.Abs(squared - 1) < .01;
        }

        void Map(ref Hand hand, double now, bool blocked, ulong pressed, HmdVector3_t forward,
            int verticalSign, ref double x, ref double y)
        {
            bool centered = x == 0 && y == 0;
            if ((pressed & Grip) == 0)
            {
                if (hand.State == State.Ready) return;
                // Never hand control back to a deflected physical stick.
                hand.State = centered ? State.Ready : State.Release;
                x = y = 0;
                return;
            }

            x = y = 0;
            if (hand.State == State.Release) return;
            bool starting = hand.State == State.Ready;
            hand.State = State.Release;
            if (blocked || (starting ? !centered : now < hand.Time || now - hand.Time > .2)) return;

            double horizontal = Math.Sqrt(forward.v0 * forward.v0 + forward.v2 * forward.v2);
            // Avoid yaw singularities when the hand points nearly straight up or down.
            if (horizontal <= .17) return;
            double yaw = Math.Atan2(forward.v0, forward.v2);
            double pitch = Math.Atan2(forward.v1, horizontal);
            hand.Time = now;
            if (starting)
            {
                hand.Yaw = yaw;
                hand.Pitch = pitch;
                hand.State = State.Active;
                return;
            }

            double dx = Math.IEEERemainder(yaw - hand.Yaw, 2 * Math.PI) * Degrees;
            double dy = (pitch - hand.Pitch) * Degrees * verticalSign;
            double angle = Math.Sqrt(dx * dx + dy * dy);
            if (angle > 90) return;
            hand.State = State.Active;
            if (angle <= deadzone) return;
            double magnitude = Math.Min(1, (angle - deadzone) / (fullScale - deadzone));
            x = dx / angle * magnitude;
            y = dy / angle * magnitude;
        }
    }
}
