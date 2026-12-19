using System;
using System.Threading;
using Ugevr;

namespace UGEVR.Pose
{
    // Owned by the selected player. Only Frame crosses into the extension.
    public sealed class PoseFeedback
    {
        public const int RequestMilliseconds = 100;
        readonly Thread owner = Thread.CurrentThread;
        readonly OpenXRLocalFeedback.SoftwareHost output;
        Action<Frame> receive;
        PoseClient client;
        OpenXRLocalEvent sample;
        bool waiting, dispatching;
        float pending;
        long deadline;

        public bool Revoked { get { return output.Closed; } }
        public OpenXRLocalHand Left { get { return output.Left; } }
        public OpenXRLocalHand Right { get { return output.Right; } }

        PoseFeedback(OpenXRLocalFeedback.SoftwareHost output, Action<Frame> receive)
        {
            this.output = output;
            this.receive = receive;
        }

        public static PoseStatus Connect(OpenVrPoseHost session, OpenXRLocalFeedback recorder,
            IOpenXRLocalPlayer player, OpenXRLocalHands hand, Action<Frame> receive, out PoseFeedback grant)
        {
            grant = null;
            if (session == null || recorder == null || player == null || receive == null ||
                (hand != OpenXRLocalHands.Left && hand != OpenXRLocalHands.Right)) return PoseStatus.Invalid;
            var candidate = new PoseFeedback(recorder.OpenSoftwareHost(player, hand), receive);
            try {
                var status = OpenVrPoseRegistration.Attach(session, candidate.PoseReady, out candidate.client);
                if (status == PoseStatus.Ok) grant = candidate;
                return status;
            } finally {
                if (grant == null) candidate.output.Dispose();
            }
        }

        // The player calls this inside AcceptOpenXR. Never use this result
        // as the acceptance decision. Commit remains the player's responsibility.
        public bool Offer(IOpenXRLocalPlayer sender, OpenXRLocalEvent input)
        {
            if (Thread.CurrentThread != owner || dispatching || !output.CurrentSample(sender, input)) return false;
            if (input.Source != OpenXRLocalSource.OpenXR || input.DeviceId != 0 || input.GamepadSequence != 0 ||
                (input.Profile != 1 && input.Profile != 2) || input.Generation == 0 || input.Frame == 0) {
                Revoke();
                return false;
            }
            var previous = sample;
            if (previous.Frame != 0) {
                if (input.Generation != previous.Generation || input.Epoch != previous.Epoch ||
                    input.Profile != previous.Profile || input.Frame < previous.Frame) {
                    Revoke();
                    return false;
                }
                if (input.Frame == previous.Frame) return false;
            }
            sample = input;
            waiting = true;
            float value = pending;
            pending = 0;
            return value > 0 && input.Frame - previous.Frame == 1 &&
                   output.StagePulse(sender, input, value, deadline);
        }

        // Paired actions are delivered before pose publication for a submitted
        // frame. The extension can reply only to the next consecutive offer.
        void PoseReady(PoseBorrow borrow)
        {
            if (Revoked || !waiting) return;
            waiting = false;
            HeadPose pose;
            if (!output.Ready || borrow.TryRead(out pose) != PoseStatus.Ok ||
                pose.Generation != sample.Generation || pose.Frame != sample.Frame) return;
            deadline = output.ElapsedMilliseconds + RequestMilliseconds;
            var frame = new Frame(this, borrow);
            dispatching = true;
            try { receive(frame); }
            catch {
                output.Dispose();
                pending = 0;
                receive = null;
                throw;
            } finally {
                frame.Expire();
                dispatching = false;
            }
        }

        public bool TryConsume()
        {
            return Thread.CurrentThread == owner && !dispatching && output.TryConsumePulse();
        }

        public PoseStatus Revoke()
        {
            if (Thread.CurrentThread != owner) return PoseStatus.WrongThread;
            pending = 0;
            waiting = false;
            receive = null;
            output.Dispose();
            if (client == null) return PoseStatus.Ok;
            var result = client.Stop();
            if (result == PoseStatus.Ok) client = null;
            return result;
        }

        public sealed class Frame
        {
            readonly Thread owner = Thread.CurrentThread;
            readonly PoseBorrow borrow;
            PoseFeedback grant;
            public OpenXRLocalHands Hand { get; private set; }

            internal Frame(PoseFeedback grant, PoseBorrow borrow)
            {
                this.grant = grant;
                this.borrow = borrow;
                Hand = grant.output.Assigned;
            }

            internal void Expire() { grant = null; }

            public PoseStatus TryRead(out HeadPose pose)
            {
                pose = default(HeadPose);
                if (Thread.CurrentThread != owner) return PoseStatus.WrongThread;
                if (grant == null || grant.Revoked || !grant.output.Ready) return PoseStatus.Expired;
                return borrow.TryRead(out pose);
            }

            public PoseStatus Request(OpenXRLocalHands hand, float intensity)
            {
                if (Thread.CurrentThread != owner) return PoseStatus.WrongThread;
                if (grant == null || grant.Revoked || grant.output.ElapsedMilliseconds >= grant.deadline || !grant.output.Ready)
                    return PoseStatus.Expired;
                if (hand != Hand || !(intensity > 0 && intensity <= 1)) return PoseStatus.Invalid;
                if (grant.pending > 0) return PoseStatus.Busy;
                grant.pending = intensity;
                return PoseStatus.Ok;
            }
        }
    }
}
