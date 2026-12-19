using System;
using System.Diagnostics;
using System.Threading;

namespace Ugevr
{
    [Flags]
    public enum OpenXRLocalHands { None = 0, Left = 1, Right = 2, Both = Left | Right }

    public enum OpenXRLocalRumbleResult { Refused, WrongSource, Unsupported, Staged }

    // Software observations only. Pulse replacement restarts the bounded interval.
    public struct OpenXRLocalHand
    {
        public float Intensity { get; internal set; }
        public int FrequencyHz { get; internal set; }
        public int Pulses { get; internal set; }
        public int Stops { get; internal set; }
        internal long Deadline;

        internal void Update(float intensity, long now)
        {
            Expire(now);
            if (intensity > 0) {
                ++Pulses;
                Deadline = now + OpenXRLocalFeedback.DurationMilliseconds;
            } else if (Intensity > 0) ++Stops;
            Intensity = intensity;
        }

        internal void Expire(long now)
        {
            if (now >= Deadline) Intensity = 0;
        }
    }

    // One recorder per explicit local selection. No device or runtime hooks.
    public sealed class OpenXRLocalFeedback
    {
        public const int DurationMilliseconds = 100;
        public bool ActuatorAvailable { get { return false; } }
        public bool Closed { get { return player == null; } }
        public int Accepted { get; private set; }
        public OpenXRLocalHand Left { get { return Snapshot(left); } }
        public OpenXRLocalHand Right { get { return Snapshot(right); } }

        OpenXRLocalHand Snapshot(OpenXRLocalHand hand)
        {
            hand.Expire(now());
            return hand;
        }

        readonly Thread thread = Thread.CurrentThread;
        // Retaining a value snapshot must not keep the player or recorder alive.
        readonly object selection = new object();
        readonly Func<long> now;
        readonly bool addressed;
        Func<bool> ready;
        SoftwareHost host, pendingHost;
        long pendingDeadline;
        IOpenXRLocalPlayer player;
        OpenXRLocalHand left = new OpenXRLocalHand { FrequencyHz = 80 };
        OpenXRLocalHand right = new OpenXRLocalHand { FrequencyHz = 160 };
        OpenXRLocalEvent sample;
        ulong offer;
        bool receiving, pending;
        float low, high;

        internal OpenXRLocalFeedback(IOpenXRLocalPlayer selected, Func<long> clock, bool addressed, Func<bool> ready)
        {
            player = selected;
            this.addressed = addressed;
            this.ready = ready;
            if (clock == null) {
                var timer = Stopwatch.StartNew();
                clock = () => timer.ElapsedMilliseconds;
            }
            now = clock;
        }

        internal void Begin(ref OpenXRLocalEvent input)
        {
            input.FeedbackSelection = selection;
            input.Offer = checked(++offer);
            sample = input;
            receiving = true;
        }

        // A true return stages one reply. Refusal or ownership loss inside
        // AcceptOpenXR discards it before either software hand is updated.
        public bool TryRumble(IOpenXRLocalPlayer sender, OpenXRLocalEvent input, float lowMotor, float highMotor)
        {
            return !addressed && StageRumble(sender, input, input.Source, input.DeviceId, lowMotor, highMotor)
                == OpenXRLocalRumbleResult.Staged;
        }

        public OpenXRLocalRumbleResult StageRumble(IOpenXRLocalPlayer sender, OpenXRLocalEvent input,
            OpenXRLocalSource commandSource, int commandDeviceId, float lowMotor, float highMotor)
        {
            if (!Current(sender, input) || pending) return OpenXRLocalRumbleResult.Refused;
            if (commandSource != sample.Source || commandDeviceId != sample.DeviceId)
                return OpenXRLocalRumbleResult.WrongSource;
            if (Single.IsNaN(lowMotor) || Single.IsInfinity(lowMotor) ||
                Single.IsNaN(highMotor) || Single.IsInfinity(highMotor)) return OpenXRLocalRumbleResult.Unsupported;
            low = Math.Max(0f, Math.Min(1f, lowMotor));
            high = Math.Max(0f, Math.Min(1f, highMotor));
            pending = true;
            return OpenXRLocalRumbleResult.Staged;
        }

        bool Current(IOpenXRLocalPlayer sender, OpenXRLocalEvent input)
        {
            return Thread.CurrentThread == thread && receiving && ReferenceEquals(player, sender) &&
                input.FeedbackSelection == selection && input.Offer == offer && input.Phase == OpenXRLocalPhase.Sample &&
                input.Source == sample.Source && input.DeviceId == sample.DeviceId &&
                input.GamepadSequence == sample.GamepadSequence && input.Generation == sample.Generation &&
                input.Epoch == sample.Epoch && input.Frame == sample.Frame && input.DisplayTime == sample.DisplayTime &&
                input.Profile == sample.Profile;
        }

        internal void Commit()
        {
            receiving = false;
            if (!pending) return;
            pending = false;
            long time = now();
            if (pendingHost != null && time >= pendingDeadline) {
                pendingHost = null;
                return;
            }
            left.Update(low, time);
            right.Update(high, time);
            ++Accepted;
            if (pendingHost != null) {
                pendingHost.LastPulse = Accepted;
                pendingHost = null;
            }
            if (host != null) host.CancelSilentHands(low, high, time);
        }

        internal void Close()
        {
            receiving = pending = false;
            pendingHost = null;
            player = null;
            ready = null;
            if (host != null) host.Dispose();
            long time = now();
            left.Update(0, time);
            right.Update(0, time);
        }

        public SoftwareHost OpenSoftwareHost(IOpenXRLocalPlayer sender, OpenXRLocalHands hands)
        {
            if (Thread.CurrentThread != thread || Closed || host != null || !ReferenceEquals(sender, player) ||
                hands == OpenXRLocalHands.None || (hands & ~OpenXRLocalHands.Both) != 0 || !ready())
                throw new InvalidOperationException("Expected the selected player and explicit software hands");
            return host = new SoftwareHost(this, hands);
        }

        // A single consumer with two private simulated outputs. Never forwards to
        // an SDK observer, an Input System device or a runtime vibration command.
        public sealed class SoftwareHost : IDisposable
        {
            OpenXRLocalFeedback owner;
            int seen;
            internal int LastPulse;
            OpenXRLocalHand left, right;
            public OpenXRLocalHands Assigned { get; private set; }
            public OpenXRLocalHands LastUnassigned { get; private set; }
            public bool ActuatorAvailable { get { return false; } }
            public bool Closed { get { return owner == null; } }
            public OpenXRLocalHand Left { get { return Closed ? left : owner.Snapshot(left); } }
            public OpenXRLocalHand Right { get { return Closed ? right : owner.Snapshot(right); } }

            internal SoftwareHost(OpenXRLocalFeedback source, OpenXRLocalHands hands)
            {
                owner = source;
                Assigned = hands;
                seen = source.Accepted; // No playback of pre-attachment commands.
                left.FrequencyHz = source.left.FrequencyHz;
                right.FrequencyHz = source.right.FrequencyHz;
            }

            // Request, staging and commit share the selection's monotonic clock.
            public long ElapsedMilliseconds
            {
                get {
                    if (owner == null || Thread.CurrentThread != owner.thread)
                        throw new InvalidOperationException("Expected the active software host thread");
                    return owner.now();
                }
            }

            public bool CurrentSample(IOpenXRLocalPlayer sender, OpenXRLocalEvent input)
            {
                return owner != null && owner.Current(sender, input);
            }

            public bool Ready
            {
                get {
                    var source = owner;
                    return source != null && Thread.CurrentThread == source.thread && source.ready();
                }
            }

            // Only the explicitly selected hand. Retire this reply if the
            // software host closes before the player finishes acceptance.
            public bool StagePulse(IOpenXRLocalPlayer sender, OpenXRLocalEvent input, float intensity, long deadlineMs)
            {
                var source = owner;
                if (source == null || (Assigned != OpenXRLocalHands.Left && Assigned != OpenXRLocalHands.Right) ||
                    Thread.CurrentThread != source.thread || !(intensity > 0 && intensity <= 1))
                    return false;
                long time = source.now();
                if (deadlineMs <= time || deadlineMs - time > DurationMilliseconds)
                    return false;
                if (source.StageRumble(sender, input, OpenXRLocalSource.OpenXR, 0,
                    Assigned == OpenXRLocalHands.Left ? intensity : 0,
                    Assigned == OpenXRLocalHands.Right ? intensity : 0) != OpenXRLocalRumbleResult.Staged)
                    return false;
                source.pendingHost = this;
                source.pendingDeadline = deadlineMs;
                return true;
            }

            // A direct player rumble must never be attributed to an extension.
            public bool TryConsumePulse()
            {
                int before = left.Pulses + right.Pulses;
                return owner != null && LastPulse == owner.Accepted && TryConsume() &&
                    left.Pulses + right.Pulses != before;
            }

            // A zero is a stop even if the next host tick is delayed or skipped.
            internal void CancelSilentHands(float low, float high, long time)
            {
                if (low == 0) left.Update(0, time);
                if (high == 0) right.Update(0, time);
            }

            public bool TryConsume()
            {
                var source = owner;
                if (source == null || Thread.CurrentThread != source.thread || !source.ready() ||
                    seen == source.Accepted) return false;
                seen = source.Accepted;
                long time = source.now();
                LastUnassigned = OpenXRLocalHands.None;
                Apply(OpenXRLocalHands.Left, source.left, ref left, time);
                Apply(OpenXRLocalHands.Right, source.right, ref right, time);
                return true;
            }

            void Apply(OpenXRLocalHands hand, OpenXRLocalHand input, ref OpenXRLocalHand output, long time)
            {
                input.Expire(time);
                if (input.Intensity == 0) return;
                if ((Assigned & hand) == 0) {
                    LastUnassigned |= hand;
                    return;
                }
                output.Update(input.Intensity, time);
                output.Deadline = input.Deadline;
            }

            public void Dispose()
            {
                if (Closed) return;
                if (Thread.CurrentThread != owner.thread)
                    throw new InvalidOperationException("Wrong feedback host thread");
                long time = owner.now();
                if (owner.pendingHost == this) {
                    owner.pendingHost = null;
                    owner.pending = false;
                }
                owner.host = null;
                owner = null;
                CancelSilentHands(0, 0, time);
            }
        }
    }
}
