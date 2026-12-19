using System;
using System.Diagnostics;
using System.Threading;

namespace Ugevr
{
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

    // One recorder per explicit local selection. No device, runtime or output hook.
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
        IOpenXRLocalPlayer player;
        OpenXRLocalHand left = new OpenXRLocalHand { FrequencyHz = 80 };
        OpenXRLocalHand right = new OpenXRLocalHand { FrequencyHz = 160 };
        OpenXRLocalEvent sample;
        ulong offer;
        bool receiving, pending;
        float low, high;

        internal OpenXRLocalFeedback(IOpenXRLocalPlayer selected, Func<long> clock = null)
        {
            player = selected;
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
            if (Thread.CurrentThread != thread || !receiving || pending || !ReferenceEquals(player, sender) ||
                input.FeedbackSelection != selection || input.Offer != offer || input.Phase != OpenXRLocalPhase.Sample ||
                input.Source != sample.Source || input.DeviceId != sample.DeviceId ||
                input.GamepadSequence != sample.GamepadSequence || input.Generation != sample.Generation ||
                input.Epoch != sample.Epoch || input.Frame != sample.Frame || input.DisplayTime != sample.DisplayTime ||
                input.Profile != sample.Profile || Single.IsNaN(lowMotor) || Single.IsInfinity(lowMotor) ||
                Single.IsNaN(highMotor) || Single.IsInfinity(highMotor)) return false;
            low = Math.Max(0f, Math.Min(1f, lowMotor));
            high = Math.Max(0f, Math.Min(1f, highMotor));
            pending = true;
            return true;
        }

        internal void Commit()
        {
            receiving = false;
            if (!pending) return;
            pending = false;
            long time = now();
            left.Update(low, time);
            right.Update(high, time);
            ++Accepted;
        }

        internal void Close()
        {
            receiving = pending = false;
            player = null;
            long time = now();
            left.Update(0, time);
            right.Update(0, time);
        }
    }
}
